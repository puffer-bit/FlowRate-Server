using System.Collections.Immutable;
using Server.Application.Coordinator.Events;
using Server.Core.Models.HybridSession;
using Shared.Enums;

namespace Server.Application.Coordinator.Sessions.Hybrid.Peers;

/// <summary>Drawing of the viewers on a shared screen.</summary>
public partial class HybridSessionPeerManager
{
    public Task<ErrorCode?> SetScreenDrawingAsync(int userId, bool isAllowed, IReadOnlyCollection<int> forbiddenUserIds) =>
        LockedAsync<ErrorCode?>(async () =>
    {
        if (!_peers.TryGetValue(userId, out var sharer))
            return ErrorCode.PeerNotFound;
        if (!sharer.IsScreenShareActive)
            return ErrorCode.MediaNotActive;

        var previous = sharer.ScreenDrawing;
        var drawing = new ScreenDrawing(isAllowed, forbiddenUserIds.ToImmutableHashSet());
        sharer.SetScreenDrawing(drawing);

        // First who may not, so their client does not offer to draw for a moment
        foreach (var changedUserId in drawing.ForbiddenUserIds.SymmetricExcept(previous.ForbiddenUserIds))
            if (_peers.TryGetValue(changedUserId, out var peer))
                await TellForbiddenAsync(peer, userId, drawing.ForbiddenUserIds.Contains(changedUserId));

        if (previous.IsAllowed != isAllowed)
            await _coordinatorEventBus.PublishAsync(new HybridSessionScreenDrawingChangedEvent(Model.Id, userId, isAllowed));
        return null;
    }, timedOut: ErrorCode.TimedOut);

    // Without the lock, which is held while the SFU is asked: everything read here is replaced whole
    public IReadOnlyList<string> GetDrawingReceivers(int userId, string connectionId, int sharerUserId)
    {
        if (!_peers.TryGetValue(userId, out var author) || author.ConnectionId != connectionId
            || !author.WatchedScreenShares.Contains(sharerUserId)
            || !_peers.TryGetValue(sharerUserId, out var sharer) || !sharer.IsScreenShareActive
            || !sharer.ScreenDrawing.IsAllowedFor(userId))
            return [];

        var receivers = new List<string>();
        foreach (var (peerUserId, peer) in _peers)
            if (peerUserId != userId && peer.ConnectionId != null
                && (peerUserId == sharerUserId || peer.WatchedScreenShares.Contains(sharerUserId)))
                receivers.Add(peer.ConnectionId);
        return receivers;
    }

    private Task TellForbiddenAsync(Peer peer, int sharerUserId, bool isForbidden) =>
        _coordinatorEventBus.PublishAsync(new HybridSessionScreenDrawingForbiddenEvent(Model.Id, peer.UserId, sharerUserId,
            isForbidden, peer.ConnectionId));
}
