using Microsoft.Extensions.Logging;
using Server.Application.Coordinator.Connections;
using Server.Application.Coordinator.Sessions.Hybrid.Peers;
using Shared.Enums;
using Shared.Models.DataTransferObjects;

namespace Server.Application.Coordinator.Sessions.Hybrid;

/// <summary>Places kept for users whose connection was lost.</summary>
public partial class HybridSessionManager
{
    public async Task<bool> HoldConnectionAsync(int userId, string connectionId, string? address, TimeSpan keepFor)
    {
        var isKept = await HoldCallsOfConnectionAsync(userId, connectionId, address, keepFor);
        foreach (var session in _sessions.Values)
        {
            if (session.Model.CallDevices != null || !session.PeerManager.HasPeer(userId))
                continue;

            try
            {
                isKept |= await session.PeerManager.HoldPeerOfConnectionAsync(userId, connectionId, address, keepFor);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Keeping the place of user {UserId} in hybrid session {SessionId} failed.",
                    userId, session.Model.Id);
            }
        }

        return isKept;
    }

    public async Task<ErrorCode?> ResumePeerAsync(int sessionId, int userId, string clientEpoch, string connectionId,
        Action<ResumedPeer> answer)
    {
        // Not while the user joins, is moved or takes a call
        await _callsLock.WaitAsync();
        try
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
                return ErrorCode.SessionNotFound;
            if (!_callConnections.ClientConnections.TryGetValue(connectionId, out var connection))
                return ErrorCode.Conflict;

            var call = session.Model.CallDevices != null ? ActiveCallOf(sessionId) : null;
            if (session.Model.CallDevices != null && call?.IsJoined(userId) != true)
                return ErrorCode.NotMember;

            var result = await session.PeerManager.ResumePeerAsync(userId, clientEpoch, connection.UserSessionId,
                connectionId, resumed =>
                {
                    // Before the answer: whatever the client sends after it must already come from the device in the
                    // call, and the client must not learn that it is back while it still counts as another device
                    if (call != null)
                    {
                        call.Devices[userId] = connectionId;
                        PublishCall(call, []);
                    }

                    answer(resumed);
                });
            if (result != null)
                return call != null && IsCallTakenOver(call, userId, connection) ? ErrorCode.CallAnsweredElsewhere : result;

            // Lost again meanwhile: its loss was handled before the place was its own, so nothing else gives it up
            var isLostAgain = !_callConnections.ClientConnections.ContainsKey(connectionId);
            if (isLostAgain && call != null)
                await LeaveAsync(call, userId);
            else if (isLostAgain)
                await session.PeerManager.RemovePeerOfConnectionAsync(userId, connectionId);
            return null;
        }
        finally { _callsLock.Release(); }
    }

    public async Task ReleaseHeldPeersAsync(Func<HeldPeer, bool> matches)
    {
        foreach (var session in _sessions.Values)
        {
            try
            {
                await session.PeerManager.ReleaseHeldPeersAsync(matches);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Giving up kept places in hybrid session {SessionId} failed.", session.Model.Id);
            }
        }

        await LeaveCallsWithoutPlaceAsync();
    }

    /// <summary>
    /// Keeps the user in the call they are in from this connection. The call itself still names the lost connection as
    /// their device; returning puts the new one there, and that is how <see cref="FollowCallHoldAsync"/> knows of it.
    /// </summary>
    private async Task<bool> HoldCallsOfConnectionAsync(int userId, string connectionId, string? address, TimeSpan keepFor)
    {
        var isKept = false;
        await _callsLock.WaitAsync();
        try
        {
            foreach (var call in _calls.Values.Where(c => c.State == ChatCallState.Active
                         && c.Selected(userId, connectionId)).ToList())
            {
                if (await HoldCallPeerAsync(call, userId, connectionId, address, keepFor))
                {
                    isKept = true;
                    _ = FollowCallHoldAsync(call, userId, connectionId, keepFor);
                }
                else
                    await LeaveAsync(call, userId);
            }
        }
        finally { _callsLock.Release(); }

        return isKept;
    }

    private async Task<bool> HoldCallPeerAsync(Call call, int userId, string connectionId, string? address,
        TimeSpan keepFor)
    {
        try
        {
            return call.Session is { } session
                   && await session.PeerManager.HoldPeerOfConnectionAsync(userId, connectionId, address, keepFor);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Keeping the place of user {UserId} in call {CallId} failed.", userId, call.Id);
            return false;
        }
    }

    /// <summary>Takes the user out of the call when they did not return in time; the last one out ends it.</summary>
    private async Task FollowCallHoldAsync(Call call, int userId, string connectionId, TimeSpan keepFor)
    {
        try
        {
            await Task.Delay(keepFor, _time, _lifetime.Token);
            await _callsLock.WaitAsync(_lifetime.Token);
            try
            {
                if (call.State == ChatCallState.Active && call.Selected(userId, connectionId))
                    await LeaveAsync(call, userId);
            }
            finally { _callsLock.Release(); }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Following the kept place of user {UserId} in call {CallId} failed.", userId, call.Id);
        }
    }

    /// <summary>Whether the user is in the call from another device of theirs, which is connected.</summary>
    private bool IsCallTakenOver(Call call, int userId, IClientConnection connection) =>
        call.Devices.TryGetValue(userId, out var selected) && selected != connection.ConnectionId
        && _callConnections.ClientConnections.TryGetValue(selected, out var other)
        && other.UserSessionId != connection.UserSessionId;

    /// <summary>The place of a user was given up while they were away, so they are not in the call either.</summary>
    private async Task LeaveCallsWithoutPlaceAsync()
    {
        await _callsLock.WaitAsync();
        try
        {
            foreach (var call in _calls.Values.Where(c => c.State == ChatCallState.Active).ToList())
                foreach (var (userId, connectionId) in call.Devices.ToArray())
                    if (!_callConnections.ClientConnections.ContainsKey(connectionId)
                        && call.Session?.PeerManager.HasPeer(userId) != true)
                        await LeaveAsync(call, userId);
        }
        finally { _callsLock.Release(); }
    }

    /// <summary>The device a user joins from, which alone may return to the place.</summary>
    private Guid? DeviceOf(string? connectionId) =>
        connectionId != null && _callConnections.ClientConnections.TryGetValue(connectionId, out var connection)
            ? connection.UserSessionId
            : null;
}
