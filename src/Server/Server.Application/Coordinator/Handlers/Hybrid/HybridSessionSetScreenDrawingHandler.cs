using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Sessions.Hybrid;
using Shared.Models;
using Shared.Models.Requests.SessionActions.HybridSession;

namespace Server.Application.Coordinator.Handlers.Hybrid;

public sealed class HybridSessionSetScreenDrawingHandler(IHybridSessionManager sessionManager, IMessageSender messageSender)
    : HybridSessionRequestHandler<HybridSessionSetScreenDrawingRequest>(sessionManager, messageSender)
{
    protected override int GetSessionId(HybridSessionSetScreenDrawingRequest request) => request.SessionId;

    protected override bool DrivesOwnPeer => true;

    protected override async Task<BaseMessage> HandleAsync(HybridSessionSetScreenDrawingRequest request, IHybridSession session) =>
        request.Answer(await session.PeerManager.SetScreenDrawingAsync(request.SenderId, request.IsAllowed,
            request.ForbiddenUserIds ?? []), request.ToResponse);
}
