using Shared.Enums;
using Shared.Models;
using Shared.Models.Requests;
using Server.Application.Coordinator.Sessions.Hybrid;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Sessions.Chat;
using Server.Application.Coordinator.Sessions.Hybrid.Peers;
using Server.Application.Coordinator.Users;
using Server.Application.Coordinator.Authentication;

namespace Server.Application.Coordinator.Handlers.Hybrid;

/// <summary>
/// A request aimed at one hybrid session: find the session, act on it and answer the sender.
/// The sender is always the authenticated user of the connection. A user can be connected from several devices,
/// but takes part in a session from one: what drives the media of the peer is taken only from that connection.
/// </summary>
public abstract class HybridSessionRequestHandler<TRequest> : IMessageHandler<TRequest> where TRequest : Request
{
    private readonly IHybridSessionManager _sessionManager;
    private readonly IMessageSender _messageSender;

    protected HybridSessionRequestHandler(IHybridSessionManager sessionManager, IMessageSender messageSender)
    {
        _sessionManager = sessionManager;
        _messageSender = messageSender;
    }

    public async Task<HandleMessageResult> HandleMessage(TRequest? request, string connectionId)
    {
        if (request == null)
            return HandleMessageResult.ForbiddenRequest;

        BaseMessage response;
        if (!_sessionManager.TryGetSession(GetSessionId(request), out var session))
            response = request.ToError(SessionNotFound(request));
        else if (session.Model.CallDevices is { } devices &&
            (!devices.TryGetValue(request.SenderId, out var selected) || selected != connectionId)
            && !MayReadCall(request, session)
            && !(EndsHeldPeer && session.PeerManager.IsHeld(request.SenderId)))
            response = request.ToError(ErrorCode.NotMember);
        else if (DrivesOwnPeer && !session.PeerManager.IsPeerOf(request.SenderId, connectionId)
                 && !(EndsHeldPeer && session.PeerManager.IsHeld(request.SenderId)))
            response = request.ToError(ErrorCode.NotMember);
        else
            response = await HandleAsync(request, session, connectionId);

        _messageSender.SendMessageById(connectionId, response);
        return HandleMessageResult.NoError;
    }

    protected abstract int GetSessionId(TRequest request);

    /// <summary>
    /// Whether the sender may send the request to a chat call without being in it from this connection. Only the
    /// device selected for the call acts in it otherwise.
    /// </summary>
    protected virtual bool MayReadCall(TRequest request, IHybridSession session) => false;

    /// <summary>The request drives the peer of the sender, so only the connection the peer is on may send it.</summary>
    protected virtual bool DrivesOwnPeer => false;

    /// <summary>
    /// The request may also come from another connection of the user while the one of the peer is lost: leaving, which
    /// the user chose before being back.
    /// </summary>
    protected virtual bool EndsHeldPeer => false;

    protected virtual Task<BaseMessage> HandleAsync(TRequest request, IHybridSession session, string connectionId) =>
        HandleAsync(request, session);

    protected abstract Task<BaseMessage> HandleAsync(TRequest request, IHybridSession session);

    /// <summary>Why a session that is not among the hybrid ones is not found.</summary>
    protected virtual ErrorCode SessionNotFound(TRequest request) => ErrorCode.SessionNotFound;
}
