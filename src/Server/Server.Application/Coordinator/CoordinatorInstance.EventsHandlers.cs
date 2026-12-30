using Microsoft.Extensions.Logging;
using Server.Application.Coordinator.Connections;
using Server.Application.Coordinator.Sessions.Hybrid.Peers;
using Server.Application.Mappers;
using Server.Core.Models.User;
using Shared.Enums.User;
using Shared.Models;
using Shared.Models.DataTransferObjects;
using Shared.Models.Notifications.CoordinatorInfo;

namespace Server.Application.Coordinator;

/// <summary>Reactions to connections and users coming and going.</summary>
public partial class CoordinatorInstance
{
    private void SubscribeToEvents()
    {
        _connectionManager.ConnectionClosed += OnConnectionClosed;

        _heartbeatManager.TimeoutOccured += OnHeartbeatTimeout;

        _userManager.UserConnected += OnUserConnected;
        _userManager.UserUpdated += OnUserUpdated;
        _userManager.UserDisconnected += OnUserDisconnected;
        _userManager.UserDeleted += OnUserDeleted;
        if (_devices != null)
        {
            _devices.DevicesEnded += OnDevicesEnded;
            _devices.DeviceStartedAnew += OnDeviceStartedAnew;
        }
    }

    private void UnsubscribeFromEvents()
    {
        _connectionManager.ConnectionClosed -= OnConnectionClosed;

        _heartbeatManager.TimeoutOccured -= OnHeartbeatTimeout;

        _userManager.UserConnected -= OnUserConnected;
        _userManager.UserUpdated -= OnUserUpdated;
        _userManager.UserDisconnected -= OnUserDisconnected;
        _userManager.UserDeleted -= OnUserDeleted;
        if (_devices != null)
        {
            _devices.DevicesEnded -= OnDevicesEnded;
            _devices.DeviceStartedAnew -= OnDeviceStartedAnew;
        }
    }

    private void OnHeartbeatTimeout(string connectionId) => DetachConnectionUser(connectionId, "Connection is timed out", connection => !connection.IsClosed);

    private void OnConnectionClosed(string connectionId) => DetachConnectionUser(connectionId, "Connection is closed", connection => connection.IsLost);

    /// <param name="isLost">Whether the network ended the connection, asked before the server closes it.</param>
    private void DetachConnectionUser(string connectionId, string reason, Func<IClientConnection, bool> isLost)
    {
        if (!_connectionManager.TryGetConnectionById(connectionId, out var connection))
            return;

        // Only a loss keeps the place in voice; whoever left or was put out by the server is taken out at once
        var keepsPlace = isLost(connection);
        if (!_connectionManager.TryRemoveConnectionById(connectionId, out _))
            return;

        // The device was online until now: its lifetime starts from the disconnect, not from its last login
        if (connection.UserSessionId is { } deviceId)
            _ = KeepDeviceAliveAsync(deviceId);

        if (connection.UserId is not { } userId)
            return;

        _userManager.DetachConnection(connection, reason);
        _ = keepsPlace
            ? HoldPlaceAsync(userId, connection)
            : RemoveConnectionFromAllSessionsAsync(userId, connectionId);
    }

    /// <summary>
    /// Counted from the last sign of the client: a silent network is noticed late, and the others should not see the
    /// user for long after that.
    /// </summary>
    private static TimeSpan KeepPlaceFor(IClientConnection connection)
    {
        var silentFor = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(connection.LastHeartbeat);
        var left = PlaceKeptFor - silentFor;
        return left < PlaceKeptAtLeastFor ? PlaceKeptAtLeastFor : left > PlaceKeptFor ? PlaceKeptFor : left;
    }

    private async Task HoldPlaceAsync(int userId, IClientConnection connection)
    {
        var keepFor = KeepPlaceFor(connection);
        try
        {
            if (!await _hybridSessionManager.HoldConnectionAsync(userId, connection.ConnectionId, connection.IpEndpoint,
                    keepFor))
                return;

            // A ban, a removed device or a new start of the application gives up the places kept already. One that came
            // just before this place was kept did not find it, so it is looked for here.
            var user = await _userManager.GetUserAsync(userId);
            if (user == null || !await MayReturnAsync(user, connection))
                await _hybridSessionManager.ReleaseHeldPeersAsync(held => held.UserId == userId);
            else if (!user.IsBot)
                _userManager.KeepOnlinePlace(userId, keepFor);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Keeping the place of user {UserId} failed.", userId);
            await RemoveUserFromAllSessionsAsync(userId);
        }
    }

    private async Task<bool> MayReturnAsync(UserModel user, IClientConnection connection)
    {
        if (user.State is UserState.Banned or UserState.Suspended)
            return false;
        // The application is running anew by now: this was the connection of the one before, noticed late
        if (connection.UserSessionId is { } device && _connectionManager.GetUserConnections(user.Id)
                .Any(other => other.ConnectionId != connection.ConnectionId && other.UserSessionId == device
                              && other.IsStartedAnew))
            return false;
        if (_devices != null && (connection.UserSessionId is not { } deviceId || await _devices.GetAsync(deviceId) == null))
            return false;

        return Context.Model.AccessList.IsAllowed(connection.IpEndpoint)
               && (_moderation == null || await _moderation.CheckAddressAsync(connection.IpEndpoint) == null);
    }

    private void OnDevicesEnded(int userId, IReadOnlySet<Guid> deviceIds) => ReleaseHeldPeers(held =>
        held.UserId == userId && held.DeviceId is { } deviceId && deviceIds.Contains(deviceId));

    private void OnDeviceStartedAnew(int userId, Guid deviceId) =>
        ReleaseHeldPeers(held => held.UserId == userId && held.DeviceId == deviceId);

    private void ReleaseHeldPeers(Func<HeldPeer, bool> matches) => _ = _hybridSessionManager.ReleaseHeldPeersAsync(matches);

    private void OnUserConnected(UserModel user)
    {
        BroadcastUser(user, dto => new CoordinatorUserConnectedNotification(dto));
        if (!user.IsSystem)
            BroadcastOnlineUsersCount();
    }

    private void OnUserUpdated(UserModel user)
    {
        BroadcastUser(user, dto => new CoordinatorUserUpdatedNotification(dto));
    }

    private void OnUserDisconnected(UserModel user, string? reason = null)
    {
        _messageSender.BroadcastMessage(new CoordinatorUserDisconnectedNotification(user.Id, reason));
        // Clients learn of statuses from updates only; an invisible user looked offline already
        if (user.Status != UserStatus.Invisible)
            _messageSender.BroadcastMessage(new CoordinatorUserUpdatedNotification(user.ToDto()));
        BroadcastOnlineUsersCount();
    }

    /// <summary>
    /// Sends the user to everyone, and to the user themselves with their own presence when others see
    /// another one.
    /// </summary>
    private void BroadcastUser(UserModel user, Func<UserDTO, BaseMessage> notification)
    {
        if (user.OwnPresence == user.Presence)
        {
            _messageSender.BroadcastMessage(notification(user.ToDto()));
            return;
        }

        var others = _userManager.GetAllConnectedUsers().Keys.Where(id => id != user.Id);
        _messageSender.BroadcastMessage(others, notification(user.ToDto()));
        _messageSender.SendMessageByUserId(user.Id, notification(user.ToDto(user.Id)));
    }

    private void BroadcastOnlineUsersCount() =>
        _messageSender.BroadcastMessage(new CoordinatorOnlineUsersChangedNotification(_userManager.ConnectedUsersCount));

    private void OnUserDeleted(int userId)
    {
        _ = RemoveUserFromAllSessionsAsync(userId);
        _messageSender.BroadcastMessage(new CoordinatorUserDeletedNotification(userId));
    }

    private async Task KeepDeviceAliveAsync(Guid deviceId)
    {
        if (_devices == null)
            return;

        try
        {
            await _devices.KeepAliveAsync([deviceId]);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Keeping device {DeviceId} alive after its disconnect failed.", deviceId);
        }
    }

    private async Task RemoveUserFromAllSessionsAsync(int userId)
    {
        try
        {
            await _sessionManager.RemoveUserFromAllSessionsAsync(userId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Removing user {UserId} from sessions failed.", userId);
        }
    }

    private async Task RemoveConnectionFromAllSessionsAsync(int userId, string connectionId)
    {
        try
        {
            await _sessionManager.RemoveConnectionFromAllSessionsAsync(userId, connectionId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Removing user {UserId} of connection {ConnectionId} from sessions failed.", userId,
                connectionId);
        }
    }
}
