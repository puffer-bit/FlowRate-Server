using Shared.Models;
using Shared.Models.Requests.SessionActions.HybridSession;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Sessions.Hybrid;
using Server.Application.Mappers;
using Shared.Enums;

namespace Server.Application.Coordinator.Handlers.Hybrid;

/// <summary>
/// A client is back after losing its connection and takes the place kept for it. The answer is sent by the session
/// itself, in order with the changes that follow it.
/// </summary>
public class HybridSessionResumeHandler(IHybridSessionManager sessionManager, IMessageSender messageSender)
    : IMessageHandler<HybridSessionResumeRequest>
{
    public async Task<HandleMessageResult> HandleMessage(HybridSessionResumeRequest? request, string connectionId)
    {
        if (request == null)
            return HandleMessageResult.ForbiddenRequest;

        var error = await sessionManager.ResumePeerAsync(request.SessionId, request.SenderId,
            request.ClientEpoch ?? string.Empty, connectionId, resumed => messageSender.SendMessageById(connectionId,
                request.ToResponse(resumed.Peers.ToDictionary(peer => peer.Key, peer => peer.Value.ToDto()),
                    [..resumed.Inbounds], [..resumed.Outbounds])));
        if (error is { } code)
            messageSender.SendMessageById(connectionId, request.ToError(code));
        return HandleMessageResult.NoError;
    }
}
