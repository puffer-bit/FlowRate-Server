using Microsoft.Extensions.Logging;
using Shared.Enums;
using Shared.Models.Media;
using Server.Application.Abstractions.Sfu;
using Server.Application.Coordinator.Events;
using Server.Application.Mappers;
using Server.Core.Models.HybridSession;

namespace Server.Application.Coordinator.Sessions.Hybrid.Peers;

/// <summary>The camera and the screen share of a peer, and who watches them.</summary>
public partial class HybridSessionPeerManager
{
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

        var (error, outbound) = await CreateOutboundAsync(userId, MediaSourceType.Camera, MediaType.Video,
            TrackMediaSettings.ForOutbound(MediaSourceType.Camera, MediaType.Video, offer.Settings?.ToModel()), offer,
            _cameraOutbounds);
        if (outbound == null)
            return (error, null);

        var stream = outbound.ToVideoStream();
        peer.SetCameraActive(true, stream);
        await _coordinatorEventBus.PublishAsync(new HybridSessionPeerAnnouncedVideoShareEvent(Model.Id, userId, stream));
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

        var stream = outbound.ToVideoStream();
        sharer.SetScreenShareActive(true, withAudio, stream);
        await _coordinatorEventBus.PublishAsync(new HybridSessionPeerStartedScreenShareEvent(Model.Id, userId,
            HasAudio: withAudio, Stream: stream));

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

        var watchers = _videoWatchers
            .Where(key => key.OutboundId == video.Id)
            .Select(key => key.ListenerUserId)
            .ToList();

        foreach (var listenerUserId in watchers)
        {
            if (!_peers.TryGetValue(listenerUserId, out var listener) || !listener.CanReceiveMedia)
                continue;

            // One watcher without the sound still sees the picture, and the others hear it
            if (await WatchOutboundAsync(listenerUserId, audioOutbound) is not { } inbound)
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
        var settings = TrackMediaSettings.ForOutbound(MediaSourceType.Screen, mediaType, offer.Settings?.ToModel());
        if (outbounds.TryGetValue(userId, out var outbound))
        {
            // A producer keeps its profile: one paused in High cannot carry a share in Constrained Baseline
            if (_screenMediaSettings.GetValueOrDefault(outbound.Id) == settings && outbound.SSRC == offer.SSRC &&
                outbound.Profile == offer.H264Profile)
            {
                var resumeResult = await Gateway.ResumeOutbound(Model.Id, outbound.Id);
                if (resumeResult == SFUOutboundCreateResult.NoError)
                    return (null, outbound);

                _logger.LogError("Peer with ID {userId} failed to resume screen share {mediaType}. SFU service return error: {error}",
                    userId, mediaType, resumeResult);
                return (ErrorCode.SFUError, null);
            }

            // Paused producers and their consumers keep the codec and the settings they were made with, and
            // their SSRC. Replace them inside the existing peer transport when the settings changed
            // or the client offers the screen in another stream or another H.264 profile.
            if (!await ReplaceOutboundAsync(userId, outbound, outbounds))
                return (ErrorCode.SFUError, null);
        }

        var (error, created) = await CreateOutboundAsync(userId, MediaSourceType.Screen, mediaType, settings, offer,
            outbounds);
        if (created != null)
            _screenMediaSettings[created.Id] = settings;
        return (error, created);
    }

    public Task<ErrorCode?> StopScreenShareAsync(int initiatorId, int userId, bool isRestarting = false) => LockedAsync<ErrorCode?>(async () =>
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

        sharer.SetScreenShareActive(false, isRestarting: isRestarting);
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
            InitiatorOrNull(initiatorId, userId), isRestarting));

        if (result != SFUOutboundCreateResult.NoError)
        {
            _logger.LogError("Peer with ID {userId} failed to stop screen share. SFU service return error: {error}", userId, result);
            return ErrorCode.SFUError;
        }

        _logger.LogTrace("Peer with ID {userId} successful stopped screen share.", userId);
        return null;
    }, timedOut: ErrorCode.TimedOut);

    public Task<(ErrorCode? result, Inbound? inbound, Inbound? audioInbound)> SetVideoWatchAsync(
        int listenerUserId, int userId, MediaSourceType source, bool isWatching) => LockedAsync<(ErrorCode? result, Inbound? inbound, Inbound? audioInbound)>(async () =>
    {
        if (!EnsureReady("change video watch", listenerUserId))
            return (ErrorCode.SFUUnavailable, null, null);

        if (source is not (MediaSourceType.Screen or MediaSourceType.Camera))
            return (ErrorCode.UnsupportedMedia, null, null);

        if (!_peers.TryGetValue(listenerUserId, out var listener) || !_peers.TryGetValue(userId, out var sharer) ||
            listenerUserId == userId)
        {
            _logger.LogError("Peer with ID {listenerUserId} failed to change watch of {source} of peer {userId}. Peer not exists.",
                listenerUserId, source, userId);
            return (ErrorCode.PeerNotFound, null, null);
        }

        return isWatching
            ? await StartWatchingAsync(listener, sharer, source)
            : await StopWatchingAsync(listenerUserId, userId, source);
    }, timedOut: (ErrorCode.TimedOut, null, null));

    private async Task<(ErrorCode? result, Inbound? inbound, Inbound? audioInbound)> StartWatchingAsync(
        Peer listener, Peer sharer, MediaSourceType source)
    {
        var isScreen = source == MediaSourceType.Screen;
        var (outbound, audioOutbound) = GetWatchable(sharer.UserId, source);

        if (outbound == null || !(isScreen ? sharer.IsScreenShareActive : sharer.IsCameraActive))
            return (ErrorCode.MediaNotActive, null, null);

        if (!listener.CanReceiveMedia)
            return (ErrorCode.PeerNotFound, null, null);

        var inbound = await WatchOutboundAsync(listener.UserId, outbound);
        if (inbound == null)
            return (ErrorCode.SFUError, null, null);

        Inbound? audioInbound = null;
        if (sharer.IsScreenAudioActive && audioOutbound != null)
        {
            audioInbound = await WatchOutboundAsync(listener.UserId, audioOutbound);
            if (audioInbound == null)
            {
                await UnwatchOutboundAsync(listener.UserId, outbound);
                return (ErrorCode.SFUError, null, null);
            }
        }

        if (isScreen && listener.StartWatchingScreenShare(sharer.UserId))
        {
            await _coordinatorEventBus.PublishAsync(
                new HybridSessionPeerStartedWatchingScreenShareEvent(Model.Id, listener.UserId, sharer.UserId));
            // They may have joined after it was forbidden
            if (sharer.ScreenDrawing.ForbiddenUserIds.Contains(listener.UserId))
                await TellForbiddenAsync(listener, sharer.UserId, isForbidden: true);
        }

        _logger.LogTrace("Peer with ID {listenerUserId} started watching {source} of peer {userId}.",
            listener.UserId, source, sharer.UserId);
        return (null, inbound, audioInbound);
    }

    /// <returns>The paused inbounds; null for one the listener did not receive.</returns>
    private async Task<(ErrorCode? result, Inbound? inbound, Inbound? audioInbound)> StopWatchingAsync(
        int listenerUserId, int userId, MediaSourceType source)
    {
        var (outbound, audioOutbound) = GetWatchable(userId, source);
        var (result, watched) = await UnwatchOutboundAsync(listenerUserId, outbound);
        var (audioResult, heard) = await UnwatchOutboundAsync(listenerUserId, audioOutbound);

        if (result == SFUInboundCreateResult.NoError)
            result = audioResult;
        if (result != SFUInboundCreateResult.NoError)
        {
            _logger.LogError("Peer with ID {listenerUserId} failed to stop watching {source} of peer {userId}. SFU service return error: {error}",
                listenerUserId, source, userId, result);
            return (ErrorCode.SFUError, null, null);
        }

        if (source == MediaSourceType.Screen)
            await ForgetScreenShareWatchAsync(listenerUserId, userId);

        if (watched != null)
            _logger.LogTrace("Peer with ID {listenerUserId} stopped watching {source} of peer {userId}.", listenerUserId, source, userId);
        return (null, watched, heard);
    }

    /// <summary>The picture of the source and the sound that goes with it; only a screen share has one.</summary>
    private (Outbound? Video, Outbound? Audio) GetWatchable(int userId, MediaSourceType source) =>
        source == MediaSourceType.Screen
            ? (_screenOutbounds.GetValueOrDefault(userId), _screenAudioOutbounds.GetValueOrDefault(userId))
            : (_cameraOutbounds.GetValueOrDefault(userId), null);

    /// <summary>
    /// Makes the listener receive one outbound it asked for, of a screen share or a camera: resumes the inbound it already has,
    /// or creates one, which starts once the listener reports it ready.
    /// </summary>
    /// <returns>Null when the SFU failed.</returns>
    private async Task<Inbound?> WatchOutboundAsync(int listenerUserId, Outbound outbound)
    {
        var key = (listenerUserId, outbound.Id);

        if (_inbounds.TryGetValue(key, out var inbound))
        {
            if (_videoWatchers.Contains(key))
                return inbound;

            var resumeResult = _readyInbounds.Contains(inbound.Id)
                ? await Gateway.ResumeInbound(Model.Id, inbound.Id)
                : SFUInboundCreateResult.NoError;
            if (resumeResult != SFUInboundCreateResult.NoError)
            {
                _logger.LogError("Peer with ID {listenerUserId} failed to resume inbound of watched outbound {outboundId}. SFU service return error: {error}",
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

        _videoWatchers.Add(key);
        return inbound;
    }

    /// <returns>The paused inbound, or null when the listener did not receive the outbound.</returns>
    private async Task<(SFUInboundCreateResult result, Inbound? inbound)> UnwatchOutboundAsync(
        int listenerUserId, Outbound? outbound)
    {
        if (outbound == null || !_videoWatchers.Remove((listenerUserId, outbound.Id)))
            return (SFUInboundCreateResult.NoError, null);

        if (!_inbounds.TryGetValue((listenerUserId, outbound.Id), out var watched))
            return (SFUInboundCreateResult.NoError, null);

        var result = await Gateway.PauseInbound(Model.Id, watched.Id);
        return result == SFUInboundCreateResult.NoError ? (result, watched) : (result, null);
    }

    private async Task PauseScreenWatchersAsync(string outboundId)
    {
        var watchers = _videoWatchers.Where(key => key.OutboundId == outboundId).ToList();

        foreach (var key in watchers)
            _videoWatchers.Remove(key);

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
}
