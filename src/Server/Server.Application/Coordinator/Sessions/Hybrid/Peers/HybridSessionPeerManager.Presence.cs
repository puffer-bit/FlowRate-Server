using Microsoft.Extensions.Logging;
using Shared.Enums;
using Server.Application.Coordinator.Events;

namespace Server.Application.Coordinator.Sessions.Hybrid.Peers;

/// <summary>What a peer tells of itself or another with no SFU call, so none of it waits behind the session lock.</summary>
public partial class HybridSessionPeerManager
{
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
}
