using Server.Application.Abstractions.Sfu;
using Microsoft.Extensions.Logging;
using Shared.Enums;
using Shared.Models.Media;
using Server.Core.Models.HybridSession;
using Server.Application.Coordinator.Events;

namespace Server.Application.Coordinator.Sessions.Hybrid.Peers;

/// <summary>
/// Media routing: which peer publishes voice and screen, and which peers consume them. Called under the lock only.
/// </summary>
public partial class HybridSessionPeerManager
{
    private readonly Dictionary<int, Outbound> _cameraOutbounds = new();
    private readonly Dictionary<int, Outbound> _voiceOutbounds = new();
    private readonly Dictionary<int, Outbound> _screenOutbounds = new();
    private readonly Dictionary<int, Outbound> _screenAudioOutbounds = new();
    private readonly Dictionary<string, HybridMediaSettings> _screenMediaSettings = new();
    private readonly Dictionary<(int ListenerUserId, string OutboundId), Inbound> _inbounds = new();
    private readonly HashSet<(int ListenerUserId, string OutboundId)> _screenWatchers = new();
    private readonly HashSet<string> _readyInbounds = new();

    public Task<(ErrorCode? result, Outbound? outbound)> StartVoiceShareAsync(int userId, OutboundOffer offer) =>
        LockedAsync<(ErrorCode? result, Outbound? outbound)>(async () =>
    {
        if (!EnsureReady("start voice share", userId))
            return (ErrorCode.SFUUnavailable, null);

        if (!_peers.TryGetValue(userId, out var speaker))
        {
            _logger.LogError("Peer with ID {userId} failed to start voice. Peer not exists.", userId);
            return (ErrorCode.PeerNotFound, null);
        }

        if (!speaker.IsAdmitted)
            return (ErrorCode.NotAdmitted, null);

        if (_voiceOutbounds.TryGetValue(userId, out var existing))
        {
            if (existing.SSRC == offer.SSRC)
                return (null, existing);

            // The client offers the voice anew, in another section: the old producer gets nothing any more
            if (!await ReplaceOutboundAsync(userId, existing, _voiceOutbounds))
                return (ErrorCode.SFUError, null);
        }

        var (result, outbound) = await Gateway.AddOutbound(Model.Id, userId, MediaSourceType.Microphone, MediaType.Audio,
            Model.Media.ForOutbound(MediaSourceType.Microphone, MediaType.Audio), offer);
        if (result != SFUOutboundCreateResult.NoError || outbound == null)
        {
            _logger.LogError("Peer with ID {userId} failed to start voice. SFU service return error: {error}", userId, result);
            return (OutboundError(result), null);
        }

        _voiceOutbounds[userId] = outbound;
        speaker.SetMicrophoneMuted(false);
        await _coordinatorEventBus.PublishAsync(new HybridSessionPeerUnmuteMicrophoneEvent(Model.Id, userId));

        await ConsumeAllAsync(_peers.Values
            .Where(listener => listener.UserId != userId && listener.CanReceiveMedia && listener.ReceivesVoices)
            .Select(listener => (listener.UserId, outbound)));

        _logger.LogTrace("Peer with ID {userId} successful started voice.", userId);
        return (null, outbound);
    }, timedOut: (ErrorCode.TimedOut, null));

    public Task<ErrorCode?> StopVoiceShareAsync(int initiatorId, int userId) => LockedAsync<ErrorCode?>(async () =>
    {
        if (!EnsureReady("stop voice share", userId))
            return ErrorCode.SFUUnavailable;

        if (!_peers.TryGetValue(userId, out var speaker))
        {
            _logger.LogError("Peer with ID {userId} failed to stop voice. Peer not exists.", userId);
            return ErrorCode.PeerNotFound;
        }

        if (!_voiceOutbounds.Remove(userId, out var outbound))
        {
            _logger.LogDebug("Peer with ID {userId} has no voice to stop.", userId);
            return null;
        }

        // With no voice outbound the microphone is off.
        if (speaker.SetMicrophoneMuted(true))
            await _coordinatorEventBus.PublishAsync(new HybridSessionPeerMuteMicrophoneEvent(Model.Id, userId,
                InitiatorOrNull(initiatorId, userId)));
        ForgetInbounds(outbound.Id);

        var result = await Gateway.RemoveOutbound(Model.Id, userId, outbound.Id);
        await _coordinatorEventBus.PublishAsync(new HybridSessionPeerStoppedVoiceShareEvent(Model.Id, userId,
            InitiatorOrNull(initiatorId, userId)));

        if (result != SFUOutboundCreateResult.NoError)
        {
            _logger.LogError("Peer with ID {userId} failed to stop voice. SFU service return error: {error}", userId, result);
            return ErrorCode.SFUError;
        }

        _logger.LogTrace("Peer with ID {userId} successful stopped voice.", userId);
        return null;
    }, timedOut: ErrorCode.TimedOut);

    public Task<ErrorCode?> SetMicrophoneMutedAsync(int initiatorId, int userId, bool isMuted) =>
        LockedAsync<ErrorCode?>(async () =>
    {
        if (!EnsureReady("change microphone mute", userId))
            return ErrorCode.SFUUnavailable;

        if (!_peers.TryGetValue(userId, out var peer))
        {
            _logger.LogError("Peer with ID {userId} failed to change microphone mute. Peer not exists.", userId);
            return ErrorCode.PeerNotFound;
        }

        if (!_voiceOutbounds.TryGetValue(userId, out var outbound))
        {
            _logger.LogDebug("Peer with ID {userId} has no voice to mute.", userId);
            return ErrorCode.MediaNotActive;
        }

        if (peer.IsMicrophoneMuted == isMuted)
            return null;

        var result = isMuted
            ? await Gateway.PauseOutbound(Model.Id, outbound.Id)
            : await Gateway.ResumeOutbound(Model.Id, outbound.Id);

        if (result != SFUOutboundCreateResult.NoError)
        {
            _logger.LogError("Peer with ID {userId} failed to change microphone mute. SFU service return error: {error}", userId, result);
            return ErrorCode.SFUError;
        }

        peer.SetMicrophoneMuted(isMuted);

        var initiator = InitiatorOrNull(initiatorId, userId);
        if (isMuted)
            await _coordinatorEventBus.PublishAsync(new HybridSessionPeerMuteMicrophoneEvent(Model.Id, userId, initiator));
        else
            await _coordinatorEventBus.PublishAsync(new HybridSessionPeerUnmuteMicrophoneEvent(Model.Id, userId, initiator));

        _logger.LogTrace("Peer with ID {userId} microphone {state}.", userId, isMuted ? "muted" : "unmuted");
        return null;
    }, timedOut: ErrorCode.TimedOut);

    // Only a flag with no SFU call, so it does not wait behind the session lock
    public async Task<ErrorCode?> SetSoundMutedAsync(int initiatorId, int userId, bool isMuted)
    {
        if (!_peers.TryGetValue(userId, out var peer) || peer.State == HybridSessionPeerState.Closed)
        {
            _logger.LogError("Peer with ID {userId} failed to change sound mute. Peer not exists.", userId);
            return ErrorCode.PeerNotFound;
        }

        if (!peer.SetSoundMuted(isMuted))
            return null;

        var initiator = InitiatorOrNull(initiatorId, userId);
        if (isMuted)
            await _coordinatorEventBus.PublishAsync(new HybridSessionPeerMuteSoundEvent(Model.Id, userId, initiator));
        else
            await _coordinatorEventBus.PublishAsync(new HybridSessionPeerUnmuteSoundEvent(Model.Id, userId, initiator));

        _logger.LogTrace("Peer with ID {userId} sound {state}.", userId, isMuted ? "muted" : "unmuted");
        return null;
    }

    // Flags and a notice with no SFU call, so neither waits behind the session lock
    public async Task<ErrorCode?> SetAfkAsync(int userId, bool isAfk, string? reason)
    {
        if (!_peers.TryGetValue(userId, out var peer) || peer.State == HybridSessionPeerState.Closed)
        {
            _logger.LogDebug("Peer with ID {userId} failed to change AFK. Peer not exists.", userId);
            return ErrorCode.PeerNotFound;
        }

        if (!peer.SetAfk(isAfk, reason))
            return null;

        if (isAfk)
            await _coordinatorEventBus.PublishAsync(new HybridSessionPeerAfkEvent(Model.Id, userId, peer.AfkReason));
        else
            await _coordinatorEventBus.PublishAsync(new HybridSessionPeerNotAfkEvent(Model.Id, userId));

        _logger.LogTrace("Peer with ID {userId} is {state}.", userId, isAfk ? "AFK" : "back");
        return null;
    }

    public async Task<ErrorCode?> PokeAsync(int initiatorId, int userId, string? message)
    {
        if (initiatorId == userId)
            return ErrorCode.CannotTargetSelf;

        if (!_peers.TryGetValue(initiatorId, out var initiator) || initiator.State == HybridSessionPeerState.Closed
            || !_peers.TryGetValue(userId, out var peer) || peer.State == HybridSessionPeerState.Closed)
            return ErrorCode.PeerNotFound;

        message = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        await _coordinatorEventBus.PublishAsync(new HybridSessionPeerPokedEvent(Model.Id, userId, initiatorId, message,
            peer.ConnectionId));

        _logger.LogTrace("Peer with ID {initiatorId} poked peer with ID {userId}.", initiatorId, userId);
        return null;
    }

    public Task<(ErrorCode? result, Outbound? outbound)> StartVideoShareAsync(int userId, OutboundOffer offer) =>
        LockedAsync<(ErrorCode? result, Outbound? outbound)>(async () =>
    {
        if (!EnsureReady("start camera", userId))
            return (ErrorCode.SFUUnavailable, null);
        if (!_peers.TryGetValue(userId, out var peer))
            return (ErrorCode.PeerNotFound, null);
        if (!peer.IsAdmitted)
            return (ErrorCode.NotAdmitted, null);
        if (_cameraOutbounds.TryGetValue(userId, out var existing))
        {
            if (existing.SSRC == offer.SSRC)
                return (null, existing);

            if (!await ReplaceOutboundAsync(userId, existing, _cameraOutbounds))
                return (ErrorCode.SFUError, null);
        }

        var (result, outbound) = await Gateway.AddOutbound(Model.Id, userId, MediaSourceType.Camera, MediaType.Video,
            Model.Media.ForOutbound(MediaSourceType.Camera, MediaType.Video), offer);
        if (result != SFUOutboundCreateResult.NoError || outbound == null)
            return (OutboundError(result), null);

        _cameraOutbounds[userId] = outbound;
        peer.SetCameraActive(true, outbound.Profile);
        await _coordinatorEventBus.PublishAsync(new HybridSessionPeerAnnouncedVideoShareEvent(Model.Id, userId, outbound.Profile));
        await ConsumeAllAsync(_peers.Values
            .Where(listener => listener.UserId != userId && listener.CanReceiveMedia && listener.ReceivesCameras)
            .Select(listener => (listener.UserId, outbound)));
        return (null, outbound);
    }, timedOut: (ErrorCode.TimedOut, null));

    public Task<ErrorCode?> StopVideoShareAsync(int initiatorId, int userId) => LockedAsync<ErrorCode?>(async () =>
    {
        if (!EnsureReady("stop camera", userId))
            return ErrorCode.SFUUnavailable;
        if (!_peers.TryGetValue(userId, out var peer))
            return ErrorCode.PeerNotFound;
        if (!_cameraOutbounds.TryGetValue(userId, out var outbound))
            return null;
        var result = await Gateway.RemoveOutbound(Model.Id, userId, outbound.Id);
        if (result != SFUOutboundCreateResult.NoError)
            return ErrorCode.SFUError;
        _cameraOutbounds.Remove(userId);
        peer.SetCameraActive(false);
        ForgetInbounds(outbound.Id);
        await _coordinatorEventBus.PublishAsync(new HybridSessionPeerStoppedVideoShareEvent(Model.Id, userId,
            InitiatorOrNull(initiatorId, userId)));
        return null;
    }, timedOut: ErrorCode.TimedOut);

    public Task<(ErrorCode? result, Outbound? outbound, Outbound? audioOutbound)> StartScreenShareAsync(
        int userId, OutboundOffer offer, OutboundOffer? audioOffer = null) => LockedAsync<(ErrorCode? result, Outbound? outbound, Outbound? audioOutbound)>(async () =>
    {
        if (!EnsureReady("start screen share", userId))
            return (ErrorCode.SFUUnavailable, null, null);

        if (!_peers.TryGetValue(userId, out var sharer))
        {
            _logger.LogError("Peer with ID {userId} failed to start screen share. Peer not exists.", userId);
            return (ErrorCode.PeerNotFound, null, null);
        }

        // Waiting for approval or rejected: such a peer may not be heard or seen
        if (!sharer.IsAdmitted)
            return (ErrorCode.NotAdmitted, null, null);

        // A running share keeps its picture; the sound it was started without is added to it
        if (sharer.IsScreenShareActive && _screenOutbounds.TryGetValue(userId, out var active))
        {
            if (sharer.IsScreenAudioActive || audioOffer == null)
                return (null, active,
                    sharer.IsScreenAudioActive ? _screenAudioOutbounds.GetValueOrDefault(userId) : null);

            var (addResult, added) = await AddScreenAudioAsync(sharer, active, audioOffer);
            return (addResult, added == null ? null : active, added);
        }

        var (videoResult, outbound) = await PublishScreenAsync(userId, MediaType.Video, offer, _screenOutbounds);
        if (outbound == null)
            return (videoResult, null, null);

        var withAudio = audioOffer != null;
        Outbound? audioOutbound = null;
        if (audioOffer != null)
        {
            (var audioResult, audioOutbound) = await PublishScreenAsync(userId, MediaType.Audio, audioOffer, _screenAudioOutbounds);
            if (audioOutbound == null)
            {
                await Gateway.PauseOutbound(Model.Id, outbound.Id);
                return (audioResult, null, null);
            }
        }

        sharer.SetScreenShareActive(true, withAudio, outbound.Profile);
        await _coordinatorEventBus.PublishAsync(new HybridSessionPeerStartedScreenShareEvent(Model.Id, userId,
            HasAudio: withAudio, Profile: outbound.Profile));

        _logger.LogTrace("Peer with ID {userId} successful started screen share, with audio: {withAudio}.", userId, withAudio);
        return (null, outbound, audioOutbound);
    }, timedOut: (ErrorCode.TimedOut, null, null));

    /// <summary>
    /// Gives a running share the sound it was started without: the producer, and the track of it to each
    /// peer that watches the share already. The picture goes on meanwhile.
    /// </summary>
    /// <returns>The sound, or the error when there is none; the share goes on without it then.</returns>
    private async Task<(ErrorCode? result, Outbound? audioOutbound)> AddScreenAudioAsync(Peer sharer, Outbound video,
        OutboundOffer audioOffer)
    {
        var userId = sharer.UserId;
        var (result, audioOutbound) = await PublishScreenAsync(userId, MediaType.Audio, audioOffer, _screenAudioOutbounds);
        if (audioOutbound == null)
            return (result, null);

        sharer.SetScreenShareActive(true, hasAudio: true);

        var watchers = _screenWatchers
            .Where(key => key.OutboundId == video.Id)
            .Select(key => key.ListenerUserId)
            .ToList();

        foreach (var listenerUserId in watchers)
        {
            if (!_peers.TryGetValue(listenerUserId, out var listener) || !listener.CanReceiveMedia)
                continue;

            // One watcher without the sound still sees the picture, and the others hear it
            if (await WatchScreenOutboundAsync(listenerUserId, audioOutbound) is not { } inbound)
                continue;

            await _coordinatorEventBus.PublishAsync(new HybridSessionPeerStartedScreenShareEvent(Model.Id, userId,
                listenerUserId, inbound, HasAudio: true));
        }

        _logger.LogTrace("Peer with ID {userId} added sound to its screen share, {count} watchers.", userId, watchers.Count);
        return (null, audioOutbound);
    }

    /// <summary>
    /// Resumes the screen outbound of the media type a previous share left paused, when the client offers
    /// it in the same stream again in the same H.264 profile and the settings are the same, or creates it.
    /// </summary>
    /// <returns>The outbound, or the error when there is none.</returns>
    private async Task<(ErrorCode? result, Outbound? outbound)> PublishScreenAsync(int userId, MediaType mediaType,
        OutboundOffer offer, Dictionary<int, Outbound> outbounds)
    {
        var media = Model.Media;
        if (outbounds.TryGetValue(userId, out var outbound))
        {
            // A producer keeps its profile: one paused in High cannot carry a share in Constrained Baseline
            if (_screenMediaSettings.GetValueOrDefault(outbound.Id) == media && outbound.SSRC == offer.SSRC &&
                outbound.Profile == offer.H264Profile)
            {
                var resumeResult = await Gateway.ResumeOutbound(Model.Id, outbound.Id);
                if (resumeResult == SFUOutboundCreateResult.NoError)
                    return (null, outbound);

                _logger.LogError("Peer with ID {userId} failed to resume screen share {mediaType}. SFU service return error: {error}",
                    userId, mediaType, resumeResult);
                return (ErrorCode.SFUError, null);
            }

            // Paused producers and their consumers keep their original codecs and buffering settings, and
            // their SSRC. Replace them inside the existing peer transport when the session settings changed
            // or the client offers the screen in another stream or another H.264 profile.
            if (!await ReplaceOutboundAsync(userId, outbound, outbounds))
                return (ErrorCode.SFUError, null);
        }

        var (result, created) = await Gateway.AddOutbound(Model.Id, userId, MediaSourceType.Screen, mediaType,
            media.ForOutbound(MediaSourceType.Screen, mediaType), offer);
        if (result != SFUOutboundCreateResult.NoError || created == null)
        {
            _logger.LogError("Peer with ID {userId} failed to start screen share {mediaType}. SFU service return error: {error}",
                userId, mediaType, result);
            return (OutboundError(result), null);
        }

        outbounds[userId] = created;
        _screenMediaSettings[created.Id] = media;
        return (null, created);
    }

    /// <summary>Removes an outbound the client offers anew, with its consumers, before the new one is created.</summary>
    /// <returns>False when the SFU failed.</returns>
    private async Task<bool> ReplaceOutboundAsync(int userId, Outbound outbound, Dictionary<int, Outbound> outbounds)
    {
        var removeResult = await Gateway.RemoveOutbound(Model.Id, userId, outbound.Id);
        if (removeResult != SFUOutboundCreateResult.NoError)
            return false;

        ForgetInbounds(outbound.Id);
        outbounds.Remove(userId);
        _screenMediaSettings.Remove(outbound.Id);
        return true;
    }

    /// <summary>An offer without the codec of the session is the client's to fix, anything else the SFU's.</summary>
    private static ErrorCode OutboundError(SFUOutboundCreateResult result) =>
        result == SFUOutboundCreateResult.UnsupportedMediaType ? ErrorCode.UnsupportedMedia : ErrorCode.SFUError;

    public Task<ErrorCode?> StopScreenShareAsync(int initiatorId, int userId) => LockedAsync<ErrorCode?>(async () =>
    {
        if (!EnsureReady("stop screen share", userId))
            return ErrorCode.SFUUnavailable;

        if (!_peers.TryGetValue(userId, out var sharer))
        {
            _logger.LogError("Peer with ID {userId} failed to stop screen share. Peer not exists.", userId);
            return ErrorCode.PeerNotFound;
        }

        if (!sharer.IsScreenShareActive || !_screenOutbounds.TryGetValue(userId, out var outbound))
        {
            _logger.LogDebug("Peer with ID {userId} has no screen share to stop.", userId);
            return null;
        }

        var audioOutbound = sharer.IsScreenAudioActive ? _screenAudioOutbounds.GetValueOrDefault(userId) : null;

        sharer.SetScreenShareActive(false);
        await PauseScreenWatchersAsync(outbound.Id);
        await ForgetWatchersOfScreenShareAsync(userId);

        var result = await Gateway.PauseOutbound(Model.Id, outbound.Id);

        if (audioOutbound != null)
        {
            await PauseScreenWatchersAsync(audioOutbound.Id);

            var audioResult = await Gateway.PauseOutbound(Model.Id, audioOutbound.Id);
            if (result == SFUOutboundCreateResult.NoError)
                result = audioResult;
        }

        await _coordinatorEventBus.PublishAsync(new HybridSessionPeerStoppedScreenShareEvent(Model.Id, userId,
            InitiatorOrNull(initiatorId, userId)));

        if (result != SFUOutboundCreateResult.NoError)
        {
            _logger.LogError("Peer with ID {userId} failed to stop screen share. SFU service return error: {error}", userId, result);
            return ErrorCode.SFUError;
        }

        _logger.LogTrace("Peer with ID {userId} successful stopped screen share.", userId);
        return null;
    }, timedOut: ErrorCode.TimedOut);

    public Task<(ErrorCode? result, Inbound? inbound, Inbound? audioInbound)> SetScreenShareWatchAsync(
        int listenerUserId, int userId, bool isWatching) => LockedAsync<(ErrorCode? result, Inbound? inbound, Inbound? audioInbound)>(async () =>
    {
        if (!EnsureReady("change screen share watch", listenerUserId))
            return (ErrorCode.SFUUnavailable, null, null);

        if (!_peers.TryGetValue(listenerUserId, out var listener) || !_peers.TryGetValue(userId, out var sharer) ||
            listenerUserId == userId)
        {
            _logger.LogError("Peer with ID {listenerUserId} failed to change watch of screen share of peer {userId}. Peer not exists.",
                listenerUserId, userId);
            return (ErrorCode.PeerNotFound, null, null);
        }

        _screenOutbounds.TryGetValue(userId, out var outbound);
        _screenAudioOutbounds.TryGetValue(userId, out var audioOutbound);

        if (!isWatching)
        {
            var (result, watched) = await UnwatchScreenOutboundAsync(listenerUserId, outbound);
            var (audioResult, heard) = await UnwatchScreenOutboundAsync(listenerUserId, audioOutbound);

            if (result != SFUInboundCreateResult.NoError || audioResult != SFUInboundCreateResult.NoError)
            {
                _logger.LogError("Peer with ID {listenerUserId} failed to stop watching screen share of peer {userId}. SFU service return error: {error}",
                    listenerUserId, userId, result != SFUInboundCreateResult.NoError ? result : audioResult);
                return (ErrorCode.SFUError, null, null);
            }

            await ForgetScreenShareWatchAsync(listenerUserId, userId);

            if (watched != null)
                _logger.LogTrace("Peer with ID {listenerUserId} stopped watching screen share of peer {userId}.", listenerUserId, userId);
            return (null, watched, heard);
        }

        if (outbound == null || !sharer.IsScreenShareActive)
            return (ErrorCode.MediaNotActive, null, null);

        if (!listener.CanReceiveMedia)
            return (ErrorCode.PeerNotFound, null, null);

        var inbound = await WatchScreenOutboundAsync(listenerUserId, outbound);
        if (inbound == null)
            return (ErrorCode.SFUError, null, null);

        Inbound? audioInbound = null;
        if (sharer.IsScreenAudioActive && audioOutbound != null)
        {
            audioInbound = await WatchScreenOutboundAsync(listenerUserId, audioOutbound);
            if (audioInbound == null)
            {
                await UnwatchScreenOutboundAsync(listenerUserId, outbound);
                return (ErrorCode.SFUError, null, null);
            }
        }

        if (listener.StartWatchingScreenShare(userId))
            await _coordinatorEventBus.PublishAsync(
                new HybridSessionPeerStartedWatchingScreenShareEvent(Model.Id, listenerUserId, userId));

        _logger.LogTrace("Peer with ID {listenerUserId} started watching screen share of peer {userId}.", listenerUserId, userId);
        return (null, inbound, audioInbound);
    }, timedOut: (ErrorCode.TimedOut, null, null));

    /// <summary>
    /// Makes the listener receive one outbound of a screen share: resumes the inbound it already has,
    /// or creates one, which starts once the listener reports it ready.
    /// </summary>
    /// <returns>Null when the SFU failed.</returns>
    private async Task<Inbound?> WatchScreenOutboundAsync(int listenerUserId, Outbound outbound)
    {
        var key = (listenerUserId, outbound.Id);

        if (_inbounds.TryGetValue(key, out var inbound))
        {
            if (_screenWatchers.Contains(key))
                return inbound;

            var resumeResult = _readyInbounds.Contains(inbound.Id)
                ? await Gateway.ResumeInbound(Model.Id, inbound.Id)
                : SFUInboundCreateResult.NoError;
            if (resumeResult != SFUInboundCreateResult.NoError)
            {
                _logger.LogError("Peer with ID {listenerUserId} failed to resume inbound of screen outbound {outboundId}. SFU service return error: {error}",
                    listenerUserId, outbound.Id, resumeResult);
                return null;
            }
        }
        else
        {
            inbound = await CreateInboundAsync(listenerUserId, outbound);
            if (inbound == null)
                return null;

            _inbounds[key] = inbound;
        }

        _screenWatchers.Add(key);
        return inbound;
    }

    /// <returns>The paused inbound, or null when the listener did not receive the outbound.</returns>
    private async Task<(SFUInboundCreateResult result, Inbound? inbound)> UnwatchScreenOutboundAsync(
        int listenerUserId, Outbound? outbound)
    {
        if (outbound == null || !_screenWatchers.Remove((listenerUserId, outbound.Id)))
            return (SFUInboundCreateResult.NoError, null);

        if (!_inbounds.TryGetValue((listenerUserId, outbound.Id), out var watched))
            return (SFUInboundCreateResult.NoError, null);

        var result = await Gateway.PauseInbound(Model.Id, watched.Id);
        return result == SFUInboundCreateResult.NoError ? (result, watched) : (result, null);
    }

    public Task<ErrorCode?> ResumeInboundsAsync(int listenerUserId, IReadOnlyCollection<string> inboundIds) =>
        LockedAsync<ErrorCode?>(async () =>
    {
        if (!EnsureReady("resume inbounds", listenerUserId))
            return ErrorCode.SFUUnavailable;

        if (!_peers.ContainsKey(listenerUserId))
        {
            _logger.LogError("Peer with ID {listenerUserId} failed to resume inbounds. Peer not exists.", listenerUserId);
            return ErrorCode.PeerNotFound;
        }

        var requested = inboundIds.ToHashSet();
        var owned = _inbounds
            .Where(pair => pair.Key.ListenerUserId == listenerUserId && requested.Contains(pair.Value.Id))
            .ToList();

        ErrorCode? result = null;
        foreach (var (key, inbound) in owned)
        {
            if (_readyInbounds.Contains(inbound.Id))
                continue;

            // An unwatched screen only waits to be watched, which resumes it then
            var isScreen = _screenOutbounds.Values.Concat(_screenAudioOutbounds.Values)
                .Any(outbound => outbound.Id == key.OutboundId);
            if (isScreen && !_screenWatchers.Contains(key))
            {
                _readyInbounds.Add(inbound.Id);
                continue;
            }

            // Marked only once resumed: a call that threw would otherwise make the retry of the
            // client skip the inbound, which then stays paused for good
            var resumeResult = await Gateway.ResumeInbound(Model.Id, inbound.Id);
            if (resumeResult == SFUInboundCreateResult.NoError)
            {
                _readyInbounds.Add(inbound.Id);
                continue;
            }

            _logger.LogError("Peer with ID {listenerUserId} failed to resume inbound {inboundId}. SFU service return error: {error}",
                listenerUserId, inbound.Id, resumeResult);
            result = ErrorCode.SFUError;
        }

        return result;
    }, timedOut: ErrorCode.TimedOut);

    private async Task PauseScreenWatchersAsync(string outboundId)
    {
        var watchers = _screenWatchers.Where(key => key.OutboundId == outboundId).ToList();

        foreach (var key in watchers)
            _screenWatchers.Remove(key);

        try
        {
            await Task.WhenAll(watchers
                .Where(key => _inbounds.ContainsKey(key))
                .Select(key => Gateway.PauseInbound(Model.Id, _inbounds[key].Id)));
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to pause watchers of outbound {outboundId}", outboundId);
        }
    }

    /// <summary>Sends the listener the running voices and cameras it receives.</summary>
    private Task ConsumeExistingOutboundsAsync(int listenerUserId) =>
        _peers.TryGetValue(listenerUserId, out var listener)
            ? ConsumeExistingOutboundsAsync(listenerUserId, listener.ReceivesVoices, listener.ReceivesCameras)
            : Task.CompletedTask;

    private Task ConsumeExistingOutboundsAsync(int listenerUserId, bool voices, bool cameras) =>
        ConsumeAllAsync((voices ? _voiceOutbounds.Values : Enumerable.Empty<Outbound>())
            .Concat(cameras ? _cameraOutbounds.Values : Enumerable.Empty<Outbound>())
            .Where(outbound => outbound.UserId != listenerUserId)
            .Select(outbound => (listenerUserId, outbound)));

    public Task<ErrorCode?> SetMediaSubscriptionAsync(int userId, bool voices, bool cameras) =>
        LockedAsync<ErrorCode?>(async () =>
    {
        if (!EnsureReady("change media subscription", userId))
            return ErrorCode.SFUUnavailable;
        if (!_peers.TryGetValue(userId, out var peer))
            return ErrorCode.PeerNotFound;
        if (!peer.IsAdmitted)
            return ErrorCode.NotAdmitted;

        var addVoices = voices && !peer.ReceivesVoices;
        var addCameras = cameras && !peer.ReceivesCameras;
        var dropVoices = !voices && peer.ReceivesVoices;
        var dropCameras = !cameras && peer.ReceivesCameras;
        peer.SetMediaSubscription(voices, cameras);

        if (dropVoices || dropCameras)
        {
            var dropped = _inbounds
                .Where(pair => pair.Key.ListenerUserId == userId
                               && (dropVoices && pair.Value.SourceType == MediaSourceType.Microphone
                                   || dropCameras && pair.Value.SourceType == MediaSourceType.Camera))
                .ToList();
            foreach (var (key, inbound) in dropped)
            {
                _inbounds.Remove(key);
                _readyInbounds.Remove(inbound.Id);
            }

            await Task.WhenAll(dropped.Select(pair => ReleaseSfuResourceAsync(userId, pair.Value.Id,
                () => Gateway.RemoveInbound(Model.Id, userId, pair.Value.Id))));
        }

        // Not connected yet: the transport connection sends what it asked for
        if ((addVoices || addCameras) && peer.CanReceiveMedia)
            await ConsumeExistingOutboundsAsync(userId, addVoices, addCameras);

        _logger.LogTrace("Peer with ID {userId} receives voices: {voices}, cameras: {cameras}.", userId, voices, cameras);
        return null;
    }, timedOut: ErrorCode.TimedOut);

    /// <summary>
    /// Whether the SFU sends the listener media of the session: an inbound of a voice or a camera (paused only while
    /// the client gets ready), or of a screen share or its sound it watches (one paused after watching is not).
    /// </summary>
    private bool IsListening(int listenerUserId) =>
        _inbounds.Any(pair => pair.Key.ListenerUserId == listenerUserId
                              && (pair.Value.SourceType is MediaSourceType.Microphone or MediaSourceType.Camera
                                  || _screenWatchers.Contains(pair.Key)));

    /// <summary>Tells the session whose listening changed; run at the end of every locked change.</summary>
    private async Task RefreshListeningAsync()
    {
        foreach (var peer in _peers.Values)
        {
            if (peer.SetListening(peer.State != HybridSessionPeerState.Closed && IsListening(peer.UserId)))
                await _coordinatorEventBus.PublishAsync(
                    new HybridSessionPeerListeningChangedEvent(Model.Id, peer.UserId, peer.IsListening));
        }
    }

    /// <summary>
    /// Creates the inbounds on the SFU in parallel, then records them one by one:
    /// the dictionaries are not thread safe, so only the SFU calls run concurrently.
    /// </summary>
    private async Task ConsumeAllAsync(IEnumerable<(int ListenerUserId, Outbound Outbound)> routes)
    {
        var missing = routes.Where(route => !_inbounds.ContainsKey((route.ListenerUserId, route.Outbound.Id))).ToList();
        if (missing.Count == 0)
            return;

        var inbounds = await Task.WhenAll(missing.Select(route => CreateInboundAsync(route.ListenerUserId, route.Outbound)));

        for (var i = 0; i < missing.Count; i++)
        {
            var (listenerUserId, outbound) = missing[i];
            if (inbounds[i] is not { } inbound)
                continue;

            _inbounds[(listenerUserId, outbound.Id)] = inbound;
            var connectionId = _peers.TryGetValue(listenerUserId, out var listener) ? listener.ConnectionId : null;
            if (outbound.SourceType == MediaSourceType.Camera)
                await _coordinatorEventBus.PublishAsync(new HybridSessionPeerStartedVideoShareEvent(Model.Id,
                    outbound.UserId, listenerUserId, inbound, connectionId));
            else
                await _coordinatorEventBus.PublishAsync(new HybridSessionPeerStartedVoiceShareEvent(Model.Id,
                    outbound.UserId, listenerUserId, inbound, connectionId));
        }
    }

    /// <returns>Null if the inbound could not be created; one failed listener does not fail the others.</returns>
    private async Task<Inbound?> CreateInboundAsync(int listenerUserId, Outbound outbound)
    {
        try
        {
            var (result, inbound) = await Gateway.AddInbound(Model.Id, listenerUserId, outbound,
                Model.Media.ForInbound(outbound.MediaType));
            if (result == SFUInboundCreateResult.NoError && inbound != null)
                return inbound;

            _logger.LogError("Failed to create inbound of outbound {outboundId} for user with ID {userId}. " +
                             "SFU service return error: {error}", outbound.Id, listenerUserId, result);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to create inbound of outbound {outboundId} for user with ID {userId}",
                outbound.Id, listenerUserId);
        }

        return null;
    }

    /// <summary>Detaches routing state first, then releases independent SFU resources in parallel.</summary>
    private async Task ReleasePeerMediaAsync(int userId, bool announceTrackStops = true)
    {
        var consumed = _inbounds.Where(pair => pair.Key.ListenerUserId == userId).ToList();
        foreach (var (key, inbound) in consumed)
        {
            _inbounds.Remove(key);
            _screenWatchers.Remove(key);
            _readyInbounds.Remove(inbound.Id);
        }

        if (_peers.TryGetValue(userId, out var peer))
        {
            foreach (var sharerId in peer.WatchedScreenShares)
                await ForgetScreenShareWatchAsync(userId, sharerId);
            peer.SetMicrophoneMuted(true);
            peer.SetScreenShareActive(false);
            peer.SetCameraActive(false);
        }

        var outbounds = new List<Outbound>();
        if (_cameraOutbounds.Remove(userId, out var camera))
            outbounds.Add(camera);
        _voiceOutbounds.Remove(userId, out var voice);
        _screenOutbounds.Remove(userId, out var screen);
        if (voice != null)
            outbounds.Add(voice);
        if (screen != null)
            outbounds.Add(screen);
        if (_screenAudioOutbounds.Remove(userId, out var screenAudio))
            outbounds.Add(screenAudio);

        foreach (var outbound in outbounds)
        {
            _screenMediaSettings.Remove(outbound.Id);
            ForgetInbounds(outbound.Id);
        }
        if (screen != null)
            await ForgetWatchersOfScreenShareAsync(userId);

        // A timeout of one resource must neither serialize nor skip the remaining cleanup.
        await Task.WhenAll(consumed.Select(pair => ReleaseSfuResourceAsync(userId, pair.Value.Id,
                () => Gateway.RemoveInbound(Model.Id, userId, pair.Value.Id)))
            .Concat(outbounds.Select(outbound => ReleaseSfuResourceAsync(userId, outbound.Id,
                () => Gateway.RemoveOutbound(Model.Id, userId, outbound.Id)))));

        // Leave/kick already release all tracks on the clients; only a rejoin needs individual stops.
        if (announceTrackStops)
        {
            if (voice != null)
                await _coordinatorEventBus.PublishAsync(new HybridSessionPeerStoppedVoiceShareEvent(Model.Id, userId));
            if (screen != null)
                await _coordinatorEventBus.PublishAsync(new HybridSessionPeerStoppedScreenShareEvent(Model.Id, userId));
            if (camera != null)
                await _coordinatorEventBus.PublishAsync(new HybridSessionPeerStoppedVideoShareEvent(Model.Id, userId));
        }
    }

    private async Task ReleaseSfuResourceAsync(int userId, string resourceId, Func<Task> release)
    {
        try
        {
            await release();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to release SFU resource {ResourceId} of user {UserId}", resourceId, userId);
        }
    }

    /// <summary>Tells the session the listener no longer watches the screen share of the user, if it did.</summary>
    private async Task ForgetScreenShareWatchAsync(int listenerUserId, int userId)
    {
        if (_peers.TryGetValue(listenerUserId, out var listener) && listener.StopWatchingScreenShare(userId))
            await _coordinatorEventBus.PublishAsync(
                new HybridSessionPeerStoppedWatchingScreenShareEvent(Model.Id, listenerUserId, userId));
    }

    private async Task ForgetWatchersOfScreenShareAsync(int userId)
    {
        foreach (var peer in _peers.Values)
            await ForgetScreenShareWatchAsync(peer.UserId, userId);
    }

    private void ForgetInbounds(string outboundId)
    {
        foreach (var key in _inbounds.Keys.Where(key => key.OutboundId == outboundId).ToList())
        {
            if (_inbounds.Remove(key, out var inbound))
                _readyInbounds.Remove(inbound.Id);
        }

        _screenWatchers.RemoveWhere(key => key.OutboundId == outboundId);
    }

    private void ResetMediaState()
    {
        _cameraOutbounds.Clear();
        _voiceOutbounds.Clear();
        _screenOutbounds.Clear();
        _screenAudioOutbounds.Clear();
        _screenMediaSettings.Clear();
        _inbounds.Clear();
        _screenWatchers.Clear();
        _readyInbounds.Clear();

        foreach (var peer in _peers.Values)
            peer.ForgetWatchedScreenShares();
    }

    private static int? InitiatorOrNull(int initiatorId, int userId) => initiatorId == userId ? null : initiatorId;
}
