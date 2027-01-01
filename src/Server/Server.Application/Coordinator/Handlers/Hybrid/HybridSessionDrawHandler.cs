using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Sessions.Hybrid;
using Server.Application.Coordinator.Users;
using Shared.Models.Notifications.SessionInfo;
using Shared.Models.Requests.SessionActions.HybridSession;

namespace Server.Application.Coordinator.Handlers.Hybrid;

/// <summary>
/// Passes what a viewer draws on to who shares the screen and to its other viewers. Never answers: the parts of a line
/// come many times a second, and one that may not be drawn is dropped.
/// </summary>
public sealed class HybridSessionDrawHandler(IHybridSessionManager sessions, IUserRelations relations, IMessageSender sender)
    : IMessageHandler<HybridSessionDrawRequest>
{
    public Task<HandleMessageResult> HandleMessage(HybridSessionDrawRequest? request, string connectionId)
    {
        if (request == null)
            return Task.FromResult(HandleMessageResult.ForbiddenRequest);

        if (sessions.TryGetSession(request.SessionId, out var session)
            && !relations.IsBlocked(request.SharerUserId, request.SenderId)
            && session.PeerManager.GetDrawingReceivers(request.SenderId, connectionId, request.SharerUserId) is { Count: > 0 } receivers)
            sender.SendDroppable(receivers, new HybridSessionDrawnNotification(request.SessionId, request.SharerUserId,
                request.SenderId, request.StrokeId, request.Points, request.Style));

        return Task.FromResult(HandleMessageResult.NoError);
    }
}
