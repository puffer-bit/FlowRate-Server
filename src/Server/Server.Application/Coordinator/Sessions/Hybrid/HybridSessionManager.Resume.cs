using Microsoft.Extensions.Logging;
using Server.Application.Coordinator.Sessions.Hybrid.Peers;
using Shared.Enums;

namespace Server.Application.Coordinator.Sessions.Hybrid;

/// <summary>Places kept for users whose connection was lost.</summary>
public partial class HybridSessionManager
{
    public async Task<bool> HoldConnectionAsync(int userId, string connectionId, string? address, TimeSpan keepFor)
    {
        await LeaveCallsOfDeviceAsync(userId, connectionId);
        var isKept = false;
        foreach (var session in _sessions.Values)
        {
            if (!session.PeerManager.HasPeer(userId))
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

            var result = await session.PeerManager.ResumePeerAsync(userId, clientEpoch, connection.UserSessionId,
                connectionId, answer);

            // Lost again meanwhile: its loss was handled before the place was its own, so nothing else gives it up
            if (result == null && !_callConnections.ClientConnections.ContainsKey(connectionId))
                await session.PeerManager.RemovePeerOfConnectionAsync(userId, connectionId);
            return result;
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
    }

    /// <summary>The device a user joins from, which alone may return to the place.</summary>
    private Guid? DeviceOf(string? connectionId) =>
        connectionId != null && _callConnections.ClientConnections.TryGetValue(connectionId, out var connection)
            ? connection.UserSessionId
            : null;
}
