using Server.Application.Abstractions.Sfu;
using Microsoft.Extensions.Logging;
using Shared.Enums;
using Shared.Models.Media;
using Server.Application.Mappers;
using Server.Core.Models.HybridSession;
using Server.Application.Coordinator.Events;

namespace Server.Application.Coordinator.Sessions.Hybrid.Peers;

/// <summary>
/// Media routing: the outbounds peers publish and the inbounds that bring them to the others. Called under the lock only.
/// </summary>
public partial class HybridSessionPeerManager
{
    private readonly Dictionary<int, Outbound> _cameraOutbounds = new();
    private readonly Dictionary<int, Outbound> _voiceOutbounds = new();
    private readonly Dictionary<int, Outbound> _screenOutbounds = new();
    private readonly Dictionary<int, Outbound> _screenAudioOutbounds = new();
    private readonly Dictionary<string, OutboundMediaSettings> _screenMediaSettings = new();
    private readonly Dictionary<(int ListenerUserId, string OutboundId), Inbound> _inbounds = new();
    // Who asked for a screen share, its sound or a camera; a camera sent without asking is not here
    private readonly HashSet<(int ListenerUserId, string OutboundId)> _videoWatchers = new();
    private readonly HashSet<string> _readyInbounds = new();

    /// <summary>Creates an outbound on the SFU and records it as the one of the user.</summary>
    /// <returns>The outbound, or the error when there is none.</returns>
    private async Task<(ErrorCode? result, Outbound? outbound)> CreateOutboundAsync(int userId, MediaSourceType source,
        MediaType mediaType, OutboundMediaSettings settings, OutboundOffer offer, Dictionary<int, Outbound> outbounds)
    {
        var (result, outbound) = await Gateway.AddOutbound(Model.Id, userId, source, mediaType, settings, offer);
        if (result != SFUOutboundCreateResult.NoError || outbound == null)
        {
            _logger.LogError("Peer with ID {userId} failed to start {source} {mediaType}. SFU service return error: {error}",
                userId, source, mediaType, result);
            return (OutboundError(result), null);
        }

        outbounds[userId] = outbound;
        return (null, outbound);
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

    /// <summary>An offer without the codec it asks for is the client's to fix, anything else the SFU's.</summary>
    private static ErrorCode OutboundError(SFUOutboundCreateResult result) =>
        result == SFUOutboundCreateResult.UnsupportedMediaType ? ErrorCode.UnsupportedMedia : ErrorCode.SFUError;

    public Task<ErrorCode?> ResumeInboundsAsync(int listenerUserId, IReadOnlyCollection<string> inboundIds) =>
        LockedAsync<ErrorCode?>(async () =>
    {
        if (!EnsureReady("resume inbounds", listenerUserId))
            return ErrorCode.SFUUnavailable;

        if (!_peers.TryGetValue(listenerUserId, out var listener))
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

            // An unwatched screen or camera only waits to be watched, which resumes it then
            if (IsSentOnRequest(listener, inbound) && !_videoWatchers.Contains(key))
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

    /// <summary>The listener receives the inbound only while it watches, rather than from the start.</summary>
    private static bool IsSentOnRequest(Peer listener, Inbound inbound) =>
        inbound.SourceType == MediaSourceType.Screen ||
        inbound.SourceType == MediaSourceType.Camera && !listener.ReceivesCameras;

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

        // Cameras it asked for one by one start over as sent to everyone: some may be paused
        if (dropVoices || dropCameras || addCameras)
        {
            var dropped = TakeInbounds((key, inbound) => key.ListenerUserId == userId
                && (dropVoices && inbound.SourceType == MediaSourceType.Microphone
                    || (dropCameras || addCameras) && inbound.SourceType == MediaSourceType.Camera));
            await Task.WhenAll(dropped.Select(inbound => ReleaseInboundAsync(userId, inbound)));
        }

        // Not connected yet: the transport connection sends what it asked for
        if ((addVoices || addCameras) && peer.CanReceiveMedia)
            await ConsumeExistingOutboundsAsync(userId, addVoices, addCameras);

        _logger.LogTrace("Peer with ID {userId} receives voices: {voices}, cameras: {cameras}.", userId, voices, cameras);
        return null;
    }, timedOut: ErrorCode.TimedOut);

    /// <summary>
    /// Whether the SFU sends the listener media of the session: an inbound that comes without asking (paused only while
    /// the client gets ready), or one it watches (one paused after watching is not).
    /// </summary>
    private bool IsListening(Peer listener) =>
        _inbounds.Any(pair => pair.Key.ListenerUserId == listener.UserId
                              && (!IsSentOnRequest(listener, pair.Value)
                                  || _videoWatchers.Contains(pair.Key)));

    /// <summary>Tells the session whose listening changed; run at the end of every locked change.</summary>
    private async Task RefreshListeningAsync()
    {
        foreach (var peer in _peers.Values)
        {
            if (peer.SetListening(peer.State != HybridSessionPeerState.Closed && IsListening(peer)))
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
                TrackMediaSettings.ForInbound(outbound.MediaType,
                    _peers.TryGetValue(listenerUserId, out var listener) ? listener.ReceiveSettings : null));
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
        var consumed = TakeInbounds((key, _) => key.ListenerUserId == userId);

        if (_peers.TryGetValue(userId, out var peer))
        {
            foreach (var sharerId in peer.WatchedScreenShares)
                await ForgetScreenShareWatchAsync(userId, sharerId);
            peer.SetMicrophoneMuted(true);
            peer.SetScreenShareActive(false);
            peer.SetCameraActive(false);
        }

        _cameraOutbounds.Remove(userId, out var camera);
        _voiceOutbounds.Remove(userId, out var voice);
        _screenOutbounds.Remove(userId, out var screen);
        _screenAudioOutbounds.Remove(userId, out var screenAudio);
        var outbounds = new[] { camera, voice, screen, screenAudio }.OfType<Outbound>().ToList();

        foreach (var outbound in outbounds)
        {
            _screenMediaSettings.Remove(outbound.Id);
            ForgetInbounds(outbound.Id);
        }
        if (screen != null)
            await ForgetWatchersOfScreenShareAsync(userId);

        // A timeout of one resource must neither serialize nor skip the remaining cleanup.
        await Task.WhenAll(consumed.Select(inbound => ReleaseInboundAsync(userId, inbound))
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

    private Task ReleaseInboundAsync(int listenerUserId, Inbound inbound) =>
        ReleaseSfuResourceAsync(listenerUserId, inbound.Id,
            () => Gateway.RemoveInbound(Model.Id, listenerUserId, inbound.Id));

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

    private void ForgetInbounds(string outboundId) => TakeInbounds((key, _) => key.OutboundId == outboundId);

    /// <summary>Forgets the inbounds that match, with whether they are ready and watched. The SFU is not told.</summary>
    private List<Inbound> TakeInbounds(Func<(int ListenerUserId, string OutboundId), Inbound, bool> matches)
    {
        var taken = _inbounds.Where(pair => matches(pair.Key, pair.Value)).ToList();
        foreach (var (key, inbound) in taken)
        {
            _inbounds.Remove(key);
            _videoWatchers.Remove(key);
            _readyInbounds.Remove(inbound.Id);
        }

        return taken.ConvertAll(pair => pair.Value);
    }

    private void ResetMediaState()
    {
        _cameraOutbounds.Clear();
        _voiceOutbounds.Clear();
        _screenOutbounds.Clear();
        _screenAudioOutbounds.Clear();
        _screenMediaSettings.Clear();
        _inbounds.Clear();
        _videoWatchers.Clear();
        _readyInbounds.Clear();

        foreach (var peer in _peers.Values)
            peer.ForgetWatchedScreenShares();
    }

    private static int? InitiatorOrNull(int initiatorId, int userId) => initiatorId == userId ? null : initiatorId;
}
