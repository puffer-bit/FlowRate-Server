using Shared.Enums;
using Shared.Models.Requests.SessionActions.ChatSession;
using Shared.Models;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Sessions;
using Server.Application.Coordinator.Sessions.Chat;
using Server.Application.Abstractions.Gateway;
using Server.Application.Coordinator.Authentication;
using Server.Application.Coordinator.Roles;

namespace Server.Application.Coordinator.Handlers.Chat;

public class DeleteTextMessageHandler : IMessageHandler<DeleteMessageRequest>
{
    private readonly IChatSessionManager _chatSessionManager;
    private readonly IMessageSender _messageSender;
    private readonly ICoordinatorPermissions? _permissions;

    public DeleteTextMessageHandler(IChatSessionManager chatSessionManager, IMessageSender messageSender,
        ICoordinatorPermissions? permissions = null)
    {
        _chatSessionManager = chatSessionManager;
        _messageSender = messageSender;
        _permissions = permissions;
    }

    public async Task<HandleMessageResult> HandleMessage(DeleteMessageRequest? request, string connectionId)
    {
        if (request == null) return HandleMessageResult.ForbiddenRequest;

        var result = await _chatSessionManager.DeleteMessageAsync(request.ChatId, request.MessageId, request.SenderId,
            MayDeleteOthersOf(request));
        var responseData = request.Answer(result, request.ToResponse);
        
        _messageSender.SendMessageById(connectionId, 
            responseData);
        
        return result == null ? HandleMessageResult.NoError : HandleMessageResult.InternalError;
    }

    // ManageMessages counts as the chat overrides it. In a server channel the role must also rank above the
    // author's, as for kicks and bans; a private chat has no ranks, and its owner deletes what they like
    private Func<int, Task<bool>>? MayDeleteOthersOf(DeleteMessageRequest request)
    {
        if (_permissions is not { } permissions || !_chatSessionManager.TryGetSession(request.ChatId, out var chat)
            || !permissions.HasIn(request.SenderId, chat, Permission.ManageMessages))
            return null;
        if (chat.IsPrivate)
            return _ => Task.FromResult(true);
        // The system user ranks above all
        return async authorId => await permissions.HighestPositionOfAsync(request.SenderId)
                                 > await permissions.HighestPositionOfAsync(authorId);
    }
}