using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Shared.Enums;
using Shared.Models.Media.Transport;
using Server.Core.Enums;
using Server.Core.Models.HybridSession;
using Server.Application.Coordinator.Events;
using Server.Application.Abstractions.Sfu;
using Server.Application.Coordinator.Authentication;

namespace Server.Application.Coordinator.Sessions.Hybrid.Peers;

/// <summary>
/// Membership of a hybrid session and its SFU gateway. Every state change runs under one lock,
/// so membership and media routing (see the Media, Voice and Video parts) never interleave.
/// </summary>
public partial class HybridSessionPeerManager : IHybridSessionPeerManager
{
    public bool IsReady => _gateway is { IsConnected: true };

    private HybridSessionModel Model { get; }

    /// <summary>Only valid after a successful <see cref="IsReady"/> check.</summary>
    private ISFUGateway Gateway => _gateway ?? throw new InvalidOperationException("SFU gateway is not assigned.");

    private readonly ILogger _logger;
    private readonly ICoordinatorEventBus _coordinatorEventBus;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _lock = new(1, 1);

    // Written under the lock only; concurrent so that snapshots can be read without it
    private readonly ConcurrentDictionary<int, Peer> _peers = new();

    private ISFUGateway? _gateway;
    private Func<Task>? _connectionLostHandler;
    private Func<Task>? _connectedHandler;
    private Func<Task>? _restartedHandler;
    private bool _isSessionLoaded;

    public HybridSessionPeerManager(
        ILogger logger,
        ICoordinatorEventBus eventBus,
        HybridSessionModel model,
        TimeProvider? time = null)
    {
        Model = model;
        _time = time ?? TimeProvider.System;

        _logger = logger;
        _coordinatorEventBus = eventBus;
    }

    public ISFUGateway? CurrentGateway => _gateway;

    public Task ChangeGatewayAsync(ISFUGateway? gateway) => LockedAsync(async () =>
    {
        if (ReferenceEquals(_gateway, gateway))
        {
            await SetStateAsync(gateway is { IsConnected: true } ? HybridSessionNodeState.Active : HybridSessionNodeState.WaitingForSFUNode);
            return;
        }

        if (_gateway != null)
        {
            _gateway.ConnectionLost -= _connectionLostHandler;
            _gateway.Connected -= _connectedHandler;
            _gateway.Restarted -= _restartedHandler;

            // The old node may still be running: free what the session holds there
            if (_isSessionLoaded && _gateway.IsConnected)
                await UnloadSessionAsync();
        }

        _gateway = gateway;
        if (gateway == null)
        {
            // Peers stay in the session and rejoin by themselves once a node is assigned again
            ResetSfuState();
            await SetStateAsync(HybridSessionNodeState.WaitingForSFUNode);
            return;
        }

        // Capture the source: callbacks already queued by a previous node must not reset its replacement.
        _connectionLostHandler = () => HandleGatewayConnectionLost(gateway);
        _connectedHandler = () => HandleGatewayConnected(gateway);
        _restartedHandler = () => HandleGatewayRestarted(gateway);
        gateway.ConnectionLost += _connectionLostHandler;
        gateway.Connected += _connectedHandler;
        gateway.Restarted += _restartedHandler;

        await SetStateAsync(gateway.IsConnected ? HybridSessionNodeState.Active : HybridSessionNodeState.WaitingForSFUNode);
        await DropSfuStateAsync(new HybridSessionSFUNodeChangedEvent(Model.Id));
    });

    public Task<(ErrorCode? result, TransportData? transportData)> AddPeerAsync(int userId,
        string clientEpoch, string? connectionId = null, PeerJoinOptions? options = null) =>
        LockedAsync<(ErrorCode? result, TransportData? transportData)>(async () =>
    {
        options ??= PeerJoinOptions.Default;

        if (Model.CallDevices is { } devices &&
            (!devices.TryGetValue(userId, out var selected) || selected != connectionId))
            return (ErrorCode.NotMember, null);
        var isNew = !_peers.TryGetValue(userId, out var peer);
        if (isNew)
        {
            if (!options.PastCapacity && Model.IsFull(_peers.Count))
                return (ErrorCode.SessionFull, null);

            peer = Peer.Join(userId, Model, connectionId, options.MayApprove);
        }
        else
        {
            if (peer!.IsRejected)
            {
                _logger.LogTrace("User with ID {userId} failed to join. Participant was rejected", userId);
                return (ErrorCode.NotAdmitted, null);
            }

            // A held peer has no device left to tell
            var replaced = !peer.IsHeld && peer.ConnectionId is { } previous && previous != connectionId ? previous : null;
            if (IsReady)
                await ReleasePeerMediaAsync(userId);
            peer.Rejoin(connectionId);

            // The device the user was on loses its media either way, so it is told even when the join fails
            if (replaced != null)
            {
                _logger.LogTrace("User with ID {userId} joined from another connection; the previous one is out.",
                    userId);
                await _coordinatorEventBus.PublishAsync(new HybridSessionPeerReplacedEvent(Model.Id, userId, replaced));
            }
        }

        // A bot receives no voices or cameras until it asks, also after a rejoin
        peer!.UseMediaByDefault(!options.IsBot, options.IsCameraOnDemand);
        peer.SetDecodedCodecs(options.DecodedCodecs);
        peer.SetReceiveSettings(options.ReceiveSettings);
        peer.SetResumable(options.IsResumable ? clientEpoch : null, options.DeviceId);

        if (!IsReady)
        {
            peer.WaitForServer();
            _peers[userId] = peer;
            await SetStateAsync(HybridSessionNodeState.WaitingForSFUNode);
            await _coordinatorEventBus.PublishAsync(new HybridSessionPeerJoinedEvent(Model.Id, peer.ToSnapshot()));
            return (null, null);
        }

        if (!_isSessionLoaded)
        {
            await Gateway.LoadSession(Model.Id);
            _isSessionLoaded = true;
        }

        var (result, transportData) = await Gateway.CreatePeerTransport(Model.Id, userId, clientEpoch);
        if (result != SFUTransportCreateResult.NoError)
        {
            _logger.LogError("User with ID {userId} failed to join. SFU service return error: {error}", userId, result);
            if (_peers.IsEmpty)
                await UnloadSessionAsync();
            return (ErrorCode.SFUError, null);
        }

        // A new peer is added only once it has a transport, so a failed join leaves nothing behind
        if (isNew)
            _peers[userId] = peer;

        _logger.LogTrace("User with ID {userId} successful joined", userId);
        await _coordinatorEventBus.PublishAsync(new HybridSessionPeerJoinedEvent(Model.Id, peer.ToSnapshot()));
        return (null, transportData);
    }, timedOut: (ErrorCode.TimedOut, null));

    public Task<ErrorCode?> ConnectPeerAsync(int userId, DTLSParameters dtlsParameters) =>
        LockedAsync<ErrorCode?>(async () =>
    {
        if (!EnsureReady("connect", userId))
            return ErrorCode.SFUUnavailable;

        if (!_peers.TryGetValue(userId, out var peer))
        {
            _logger.LogError("User with ID {userId} failed to connect. Peer not exists", userId);
            return ErrorCode.Internal;
        }

        if (peer.IsRejected)
            return ErrorCode.NotAdmitted;

        var result = await Gateway.ConnectPeerTransport(Model.Id, userId, dtlsParameters);
        if (result != SFUTransportConnectResult.NoError)
        {
            _logger.LogError("User with ID {userId} failed to connect. SFU service return error: {error}", userId, result);
            return ErrorCode.SFUError;
        }

        peer.MarkTransportConnected();
        await _coordinatorEventBus.PublishAsync(new HybridSessionPeerStateChangedEvent(Model.Id, userId, peer.State));
        _logger.LogTrace("User with ID {userId} successful connect", userId);

        if (peer.CanReceiveMedia)
            await ConsumeExistingOutboundsAsync(userId);
        return null;
    }, timedOut: ErrorCode.SFUError);

    public Task<ErrorCode?> ApprovePeerAsync(int initiatorId, int userId) => LockedAsync<ErrorCode?>(async () =>
    {
        if (!_peers.TryGetValue(userId, out var peer))
        {
            _logger.LogDebug("Attempt to approve a peer with ID {userId} failed. Peer not exists", userId);
            return ErrorCode.PeerNotFound;
        }

        var wasPending = peer.Admission == PeerAdmission.Pending;
        var result = peer.Approve();
        if (result != null)
        {
            _logger.LogDebug("Attempt to approve a peer with ID {userId} failed: {result}", userId, result);
            return result;
        }

        if (!wasPending)
            return null;

        if (!IsReady)
            peer.WaitForServer();

        await _coordinatorEventBus.PublishAsync(new HybridSessionPeerApprovedEvent(Model.Id, userId, initiatorId));
        await _coordinatorEventBus.PublishAsync(new HybridSessionPeerStateChangedEvent(Model.Id, userId, peer.State));

        if (peer.CanReceiveMedia)
            await ConsumeExistingOutboundsAsync(userId);

        _logger.LogTrace("Participant with ID {userId} approved.", userId);
        return null;
    }, timedOut: ErrorCode.TimedOut);

    public Task<ErrorCode?> RejectPeerAsync(int initiatorId, int userId, string? reason = null) =>
        LockedAsync<ErrorCode?>(async () =>
    {
        if (!_peers.TryGetValue(userId, out var peer))
        {
            _logger.LogDebug("Attempt to reject a peer with ID {userId} failed. Peer not exists", userId);
            return ErrorCode.PeerNotFound;
        }

        var result = peer.Reject();
        if (result != null)
        {
            _logger.LogDebug("Attempt to reject a peer with ID {userId} failed: {result}", userId, result);
            return result;
        }

        // A rejected peer is taken out like a kicked one and may ask to join again
        await RemovePeerLockedAsync(userId, new HybridSessionPeerRejectedEvent(Model.Id, userId, initiatorId, reason));

        _logger.LogTrace("Participant with ID {userId} rejected.", userId);
        return null;
    }, timedOut: ErrorCode.TimedOut);

    public Task<ErrorCode?> KickPeerAsync(int initiatorId, int userId, string? reason = null) =>
        initiatorId == userId
            ? Task.FromResult<ErrorCode?>(ErrorCode.CannotTargetSelf)
            : LockedAsync(() => RemovePeerLockedAsync(userId,
                new HybridSessionPeerKickedEvent(Model.Id, userId, initiatorId, reason)), ErrorCode.TimedOut);

    public Task<ErrorCode?> RemovePeerAsync(int userId) =>
        LockedAsync(() => RemovePeerLockedAsync(userId, new HybridSessionPeerLeftEvent(Model.Id, userId)),
            ErrorCode.TimedOut);

    public Task<ErrorCode?> RemoveReplacedPeerAsync(int userId) => LockedAsync(() =>
    {
        _peers.TryGetValue(userId, out var peer);
        return RemovePeerLockedAsync(userId, new HybridSessionPeerLeftEvent(Model.Id, userId), peer?.ConnectionId);
    }, ErrorCode.TimedOut);

    public Task<ErrorCode?> RemovePeerOfConnectionAsync(int userId, string connectionId) =>
        LockedAsync(() => _peers.TryGetValue(userId, out var peer) && peer.ConnectionId == connectionId
                ? RemovePeerLockedAsync(userId, new HybridSessionPeerLeftEvent(Model.Id, userId))
                : Task.FromResult<ErrorCode?>(ErrorCode.PeerNotFound),
            ErrorCode.TimedOut);

    public bool IsPeerOf(int userId, string connectionId) =>
        !_peers.TryGetValue(userId, out var peer) || peer.ConnectionId == null || peer.ConnectionId == connectionId;

    public Task KickAllPeersAsync(string? reason = null) => LockedAsync(() => KickAllPeersLockedAsync(reason));

    private async Task KickAllPeersLockedAsync(string? reason)
    {
        var canReachSfu = IsReady;

        foreach (var peer in _peers.Values)
        {
            if (canReachSfu)
                await ClosePeerTransportAsync(peer.UserId);

            peer.Close();
            await _coordinatorEventBus.PublishAsync(new HybridSessionPeerKickedEvent(Model.Id, peer.UserId, Reason: reason));
        }

        _peers.Clear();
        ResetMediaState();

        if (canReachSfu)
            await UnloadSessionAsync();
        else
            _isSessionLoaded = false;
    }

    public Task<ErrorCode?> MoveInPeerAsync(int initiatorId, int userId, string? connectionId, int sourceSessionId) =>
        LockedAsync<ErrorCode?>(async () =>
        {
            if (_peers.ContainsKey(userId))
                return ErrorCode.Conflict;

            // No transport yet: the SFU is asked for one when the client joins
            var peer = Peer.MoveIn(userId, Model, connectionId);
            _peers[userId] = peer;
            await _coordinatorEventBus.PublishAsync(
                new HybridSessionPeerMovedInEvent(Model.Id, peer.ToSnapshot(), sourceSessionId, initiatorId));

            _logger.LogTrace("User with ID {userId} was moved in from session {SourceSessionId}.", userId, sourceSessionId);
            return null;
        }, ErrorCode.TimedOut);

    public Task<ErrorCode?> MoveOutPeerAsync(int initiatorId, int userId, string? connectionId, int targetSessionId) =>
        LockedAsync(() => _peers.TryGetValue(userId, out var peer) && peer.ConnectionId == connectionId
                ? RemovePeerLockedAsync(userId,
                    new HybridSessionPeerMovedOutEvent(Model.Id, userId, targetSessionId, initiatorId))
                : Task.FromResult<ErrorCode?>(ErrorCode.PeerNotFound),
            ErrorCode.TimedOut);

    public Task<ErrorCode?> RemoveUnclaimedPeerAsync(int userId) =>
        LockedAsync(() => _peers.TryGetValue(userId, out var peer) && peer.IsAwaitingMove
                ? RemovePeerLockedAsync(userId, new HybridSessionPeerLeftEvent(Model.Id, userId))
                : Task.FromResult<ErrorCode?>(ErrorCode.PeerNotFound),
            ErrorCode.TimedOut);

    public bool IsAwaitingMove(int userId) => _peers.TryGetValue(userId, out var peer) && peer.IsAwaitingMove;

    public bool TryGetPeerConnection(int userId, out string? connectionId)
    {
        var found = _peers.TryGetValue(userId, out var peer);
        connectionId = peer?.ConnectionId;
        return found;
    }

    public bool HasPeer(int userId) => _peers.ContainsKey(userId);

    public IReadOnlyDictionary<int, PeerSnapshot> GetAllPeerSnapshots() =>
        _peers.Values.ToDictionary(peer => peer.UserId, peer => peer.ToSnapshot());

    private async Task<ErrorCode?> RemovePeerLockedAsync<TEvent>(int userId, TEvent removedEvent,
        string? replacedConnectionId = null)
        where TEvent : HybridSessionUpdatedEvent
    {
        if (!_peers.TryRemove(userId, out var peer))
        {
            _logger.LogDebug("Attempt to remove a peer with ID {userId} failed. Peer not exists.", userId);
            return ErrorCode.PeerNotFound;
        }

        // A moved peer whose client has not joined has nothing on the SFU yet
        var hasSfuState = !peer.IsAwaitingMove;
        peer.Close();
        // Membership is already removed. Clients can release tracks and animate the row immediately,
        // without waiting for SFU round trips. Preserve the concrete event type for dispatch.
        // A normal departure closes the old client's session and detaches its kick handler.
        // Tell it why it lost membership first, while it can still show the notice and play the sound.
        if (replacedConnectionId != null)
            await _coordinatorEventBus.PublishAsync(
                new HybridSessionPeerReplacedEvent(Model.Id, userId, replacedConnectionId));
        await _coordinatorEventBus.PublishAsync(removedEvent);

        // Without a reachable node the SFU state is already dropped, so leaving must not depend on it
        var canReachSfu = IsReady;
        if (canReachSfu && hasSfuState)
        {
            await ReleasePeerMediaAsync(userId, announceTrackStops: false);
            await ClosePeerTransportAsync(userId);
        }

        if (_peers.IsEmpty)
        {
            if (canReachSfu && _isSessionLoaded)
                await UnloadSessionAsync();
            else
                _isSessionLoaded = false;
        }

        _logger.LogTrace("User with ID {userId} left.", userId);
        return null;
    }

    private Task HandleGatewayConnectionLost(ISFUGateway source) => LockedAsync(async () =>
    {
        if (!ReferenceEquals(_gateway, source) || source.IsConnected)
            return;

        await SetStateAsync(HybridSessionNodeState.WaitingForSFUNode);
        await DropSfuStateAsync(new HybridSessionSFUNodeDisconnectedEvent(Model.Id));
    });

    private Task HandleGatewayConnected(ISFUGateway source) => LockedAsync(async () =>
    {
        if (!ReferenceEquals(_gateway, source) || !source.IsConnected)
            return;

        await SetStateAsync(HybridSessionNodeState.Active);
        if (!_peers.IsEmpty)
            await _coordinatorEventBus.PublishAsync(new HybridSessionSFUNodeConnectedEvent(Model.Id));
    });

    private Task HandleGatewayRestarted(ISFUGateway source) => LockedAsync(async () =>
    {
        // Nothing is loaded when the loss of the connection was noticed: the state is dropped already
        if (!ReferenceEquals(_gateway, source) || !_isSessionLoaded)
            return;

        await DropSfuStateAsync(new HybridSessionSFUNodeChangedEvent(Model.Id));
    });

    /// <summary>
    /// Everything the SFU held for this session is gone: peers have to rejoin and the session has to be loaded again.
    /// </summary>
    private async Task DropSfuStateAsync<TEvent>(TEvent notification) where TEvent : HybridSessionUpdatedEvent
    {
        ResetSfuState();

        if (!_peers.IsEmpty)
            await _coordinatorEventBus.PublishAsync(notification);
    }

    private void ResetSfuState()
    {
        ResetMediaState();
        _isSessionLoaded = false;

        foreach (var peer in _peers.Values)
            peer.WaitForServer();
    }

    private async Task SetStateAsync(HybridSessionNodeState state)
    {
        if (!Model.SetState(state))
            return;

        if (state == HybridSessionNodeState.WaitingForSFUNode)
            _logger.LogWarning("Hybrid session {SessionId} waits for an SFU node.", Model.Id);

        await _coordinatorEventBus.PublishAsync(new HybridSessionStateChangedEvent(Model.Id, state));
    }

    private bool EnsureReady(string action, int userId)
    {
        if (IsReady)
            return true;

        _logger.LogError("User with ID {userId} failed to {action}. SFU service is not ready", userId, action);
        return false;
    }

    private async Task ClosePeerTransportAsync(int userId)
    {
        if (_gateway == null)
            return;

        try
        {
            await Gateway.ClosePeerTransport(Model.Id, userId);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Failed to close the transport of user with ID {userId}", userId);
        }
    }

    private async Task UnloadSessionAsync()
    {
        _isSessionLoaded = false;
        if (_gateway == null)
            return;

        try
        {
            await Gateway.UnloadSession(Model.Id);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Failed to unload the SFU session");
        }
    }

    private async Task LockedAsync(Func<Task> action)
    {
        await _lock.WaitAsync();
        try
        {
            await action();
        }
        finally
        {
            await RefreshListeningSafeAsync();
            _lock.Release();
        }
    }

    /// <param name="timedOut">Returned when the SFU did not answer in time.</param>
    private async Task<T> LockedAsync<T>(Func<Task<T>> action, T timedOut)
    {
        await _lock.WaitAsync();
        try
        {
            return await action();
        }
        catch (TimeoutException e)
        {
            _logger.LogWarning(e, "SFU did not answer in time in hybrid session {SessionId}.", Model.Id);
            return timedOut;
        }
        finally
        {
            await RefreshListeningSafeAsync();
            _lock.Release();
        }
    }

    // Under the lock, after the change; a failed notice must not keep the lock
    private async Task RefreshListeningSafeAsync()
    {
        try
        {
            await RefreshListeningAsync();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to tell the listening peers of hybrid session {SessionId}.", Model.Id);
        }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        if (_gateway != null)
        {
            _gateway.ConnectionLost -= _connectionLostHandler;
            _gateway.Connected -= _connectedHandler;
            _gateway.Restarted -= _restartedHandler;
        }

        _lock.Dispose();
    }
}
