using Microsoft.Extensions.Logging;
using Shared.Enums;
using Server.Application.Coordinator.Events;
using Server.Core.Models.HybridSession;
using Shared.Models.Media;

namespace Server.Application.Coordinator.Sessions.Hybrid.Peers;

/// <summary>
/// Keeps the place of a peer whose connection to the server was lost. Its media goes another way, straight to the SFU,
/// so the voice goes on while the client reconnects.
/// </summary>
public partial class HybridSessionPeerManager
{
    /// <summary>The others are not told of losses shorter than this.</summary>
    public static readonly TimeSpan ReconnectingShownAfter = TimeSpan.FromSeconds(2);

    private readonly CancellationTokenSource _lifetime = new();

    public Task<bool> HoldPeerOfConnectionAsync(int userId, string connectionId, string? address, TimeSpan keepFor) =>
        LockedAsync(async () =>
        {
            if (!_peers.TryGetValue(userId, out var peer) || peer.ConnectionId != connectionId)
                return false;

            // A call is bound to its connections in more places than here, so it is left at once
            if (Model.CallDevices != null || keepFor <= TimeSpan.Zero || !peer.Hold(address))
            {
                await RemovePeerLockedAsync(userId, new HybridSessionPeerLeftEvent(Model.Id, userId));
                return false;
            }

            _logger.LogInformation("User {UserId} lost the connection; the place in hybrid session {SessionId} is kept for {Seconds} s.",
                userId, Model.Id, (int)keepFor.TotalSeconds);
            _ = FollowHoldAsync(peer, peer.HoldNumber, keepFor);
            return true;
        }, timedOut: false);

    private async Task FollowHoldAsync(Peer peer, int holdNumber, TimeSpan keepFor)
    {
        try
        {
            var shownAfter = keepFor < ReconnectingShownAfter ? keepFor : ReconnectingShownAfter;
            await Task.Delay(shownAfter, _time, _lifetime.Token);
            await LockedAsync(async () =>
            {
                if (!IsSameHold(peer, holdNumber))
                    return;

                peer.ShowReconnecting();
                await PublishReconnectingAsync(peer);
            });

            await Task.Delay(keepFor - shownAfter, _time, _lifetime.Token);
            await LockedAsync(async () =>
            {
                if (!IsSameHold(peer, holdNumber))
                    return;

                _logger.LogInformation("User {UserId} did not return to hybrid session {SessionId} in time.",
                    peer.UserId, Model.Id);
                await RemovePeerLockedAsync(peer.UserId, new HybridSessionPeerLeftEvent(Model.Id, peer.UserId));
            });
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // The session is gone, and the place with it
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Following the kept place of user {UserId} in hybrid session {SessionId} failed.",
                peer.UserId, Model.Id);
        }
    }

    private bool IsSameHold(Peer peer, int holdNumber) =>
        peer.IsHeld && peer.HoldNumber == holdNumber
        && _peers.TryGetValue(peer.UserId, out var current) && ReferenceEquals(current, peer);

    private Task PublishReconnectingAsync(Peer peer) => _coordinatorEventBus.PublishAsync(
        new HybridSessionPeerStateChangedEvent(Model.Id, peer.UserId, peer.State, peer.IsReconnecting));

    public Task<ErrorCode?> ResumePeerAsync(int userId, string clientEpoch, Guid? deviceId, string connectionId,
        Action<ResumedPeer> answer) => LockedAsync<ErrorCode?>(async () =>
    {
        if (!IsReady || !_peers.TryGetValue(userId, out var peer))
            return ErrorCode.Conflict;

        var wasShown = peer.IsReconnecting;
        if (!peer.Resume(clientEpoch, deviceId, connectionId))
            return ErrorCode.Conflict;

        // Answered under the lock: a later change must not reach the client before the state it changes
        answer(new ResumedPeer(GetAllPeerSnapshots(),
            _inbounds.Where(pair => pair.Key.ListenerUserId == userId).Select(pair => pair.Value).ToList(),
            new[] { _voiceOutbounds, _cameraOutbounds, _screenOutbounds, _screenAudioOutbounds }
                .Select(outbounds => outbounds.GetValueOrDefault(userId)).OfType<Outbound>().ToList()));

        if (wasShown)
            await PublishReconnectingAsync(peer);
        _logger.LogInformation("User {UserId} returned to hybrid session {SessionId}.", userId, Model.Id);
        return null;
    }, timedOut: ErrorCode.TimedOut);

    public Task ReleaseHeldPeersAsync(Func<HeldPeer, bool> matches) => LockedAsync(async () =>
    {
        foreach (var peer in _peers.Values)
        {
            if (peer.IsHeld && matches(new HeldPeer(peer.UserId, peer.DeviceId, peer.HeldAddress)))
                await RemovePeerLockedAsync(peer.UserId, new HybridSessionPeerLeftEvent(Model.Id, peer.UserId));
        }
    });

    public bool IsHeld(int userId) => _peers.TryGetValue(userId, out var peer) && peer.IsHeld;
}
