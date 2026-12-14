using Microsoft.Extensions.Logging;
using Shared.Enums;
using Shared.Models.Media;
using Server.Application.Abstractions.Sfu;
using Server.Application.Coordinator.Events;
using Server.Application.Mappers;
using Server.Core.Models.HybridSession;

namespace Server.Application.Coordinator.Sessions.Hybrid.Peers;

/// <summary>The voice of a peer and its microphone.</summary>
public partial class HybridSessionPeerManager
{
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

        var (error, outbound) = await CreateOutboundAsync(userId, MediaSourceType.Microphone, MediaType.Audio,
            TrackMediaSettings.ForOutbound(MediaSourceType.Microphone, MediaType.Audio, offer.Settings?.ToModel()), offer,
            _voiceOutbounds);
        if (outbound == null)
            return (error, null);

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
}
