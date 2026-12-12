using Shared.Enums;
using Shared.Enums.User;
using Shared.Models;
using Shared.Models.Requests.SessionActions.HybridSession;
using Server.Application.Coordinator.Sessions.Hybrid;
using Server.Application.Coordinator.Sessions.Chat;
using Server.Application.Coordinator.Sessions.Hybrid.Peers;
using Server.Application.Coordinator.Users;
using Server.Application.Coordinator.Authentication;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Roles;

namespace Server.Application.Coordinator.Handlers.Hybrid;

public class HybridSessionJoinHandler : HybridSessionRequestHandler<HybridSessionJoinRequest>
{
    public HybridSessionJoinHandler(IHybridSessionManager sessionManager, IMessageSender messageSender,
        ICoordinatorPermissions? permissions = null, IUserManager? users = null)
        : base(sessionManager, messageSender)
    {
        _callSessions = sessionManager;
        _permissions = permissions;
        _users = users;
    }

    private readonly IHybridSessionManager _callSessions;
    private readonly ICoordinatorPermissions? _permissions;
    private readonly IUserManager? _users;

    // A bot receives no voices or cameras until it asks
    private bool IsBot(int userId) =>
        _users?.TryGetConnectedUser(userId, out var user) == true && user!.Kind.IsBot();

    // Who may move others in past the capacity may also come in so themselves; approval still holds
    private bool MayJoinPastCapacity(int userId, IHybridSession session) =>
        session.Model.CallDevices == null
        && _permissions?.HasIn(userId, session.Model, Permission.MoveMembers) == true;

    // Who may let others in needs nobody to let them in
    private bool MayApprove(int userId, IHybridSession session) =>
        _permissions?.HasIn(userId, session.Model, Permission.ApproveMembers) == true;

    protected override int GetSessionId(HybridSessionJoinRequest request) => request.SessionId;

    protected override Task<BaseMessage> HandleAsync(HybridSessionJoinRequest request, IHybridSession session,
        string connectionId) => JoinAsync(request, session, connectionId);

    protected override Task<BaseMessage> HandleAsync(HybridSessionJoinRequest request, IHybridSession session) =>
        JoinAsync(request, session, null);

    private async Task<BaseMessage> JoinAsync(HybridSessionJoinRequest request, IHybridSession session,
        string? connectionId)
    {
        var (result, transportData) = await _callSessions.JoinPeerAsync(session.Model.Id, request.SenderId,
            request.ClientEpoch ?? string.Empty, connectionId, MayJoinPastCapacity(request.SenderId, session),
            MayApprove(request.SenderId, session), IsBot(request.SenderId), request.IsCameraOnDemand,
            request.DecodedCodecs, request.ReceiveSettings);
        return request.Answer(result, () => request.ToResponse(transportData));
    }
}
