using Server.Application.Coordinator.Sessions.Hybrid.Peers;
using Shared.Enums;
using Shared.Models.Media.Transport;

namespace Server.Application.Coordinator.Sessions.Hybrid;

public partial class HybridSessionManager
{
    public async Task<(ErrorCode? result, TransportData? transportData)> JoinPeerAsync(
        int sessionId, int userId, string clientEpoch, string? connectionId = null,
        PeerJoinOptions? options = null)
    {
        // Calls, channel joins and moderator moves must not acquire media membership concurrently.
        await _callsLock.WaitAsync();
        try
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
                return (ErrorCode.SessionNotFound, null);
            if (session.Model.CallDevices is { } devices)
            {
                // A call can have ended or selected another device since request authorization.
                if (!devices.TryGetValue(userId, out var selected) || selected != connectionId)
                    return (ErrorCode.NotMember, null);
            }
            else
            {
                if (!session.PeerManager.HasPeer(userId) && options?.PastCapacity != true
                    && session.Model.IsFull(session.PeerManager.GetAllPeerSnapshots().Count))
                    return (ErrorCode.SessionFull, null);
                var error = await LeaveOtherMediaAsync(userId, null, sessionId);
                if (error != null) return (error, null);
            }
            if (options?.IsResumable == true)
                options = options with { DeviceId = DeviceOf(connectionId) };
            return await session.PeerManager.AddPeerAsync(userId, clientEpoch, connectionId, options);
        }
        finally { _callsLock.Release(); }
    }

    private Task<ErrorCode?> ReleaseMediaPeerAsync(IHybridSession session, int userId) =>
        session.PeerManager.RemoveReplacedPeerAsync(userId);
}
