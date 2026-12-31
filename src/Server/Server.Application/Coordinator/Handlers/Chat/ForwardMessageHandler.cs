using Server.Application.Abstractions.Gateway;
using Server.Application.Coordinator.Authentication;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Roles;
using Server.Application.Coordinator.Sessions.Chat;
using Server.Application.Mappers;
using Server.Core.Models.TextChat;
using Server.Core.Models.TextChat.Messages;
using Shared.Enums;
using Shared.Models;
using Shared.Models.Requests.SessionActions.ChatSession;

namespace Server.Application.Coordinator.Handlers.Chat;

public sealed class ForwardMessageHandler(
    IChatSessionManager chats,
    ICoordinatorPermissions permissions,
    IMessageSender messageSender) : IMessageHandler<ForwardMessageRequest>
{
    public async Task<HandleMessageResult> HandleMessage(ForwardMessageRequest? request, string connectionId)
    {
        if (request == null) return HandleMessageResult.ForbiddenRequest;

        var (result, stored) = await ForwardAsync(request);
        messageSender.SendMessageById(connectionId, request.Answer(result, () => request.ToResponse(stored?.ToDto())));
        return result == null ? HandleMessageResult.NoError : HandleMessageResult.InternalError;
    }

    private async Task<(ErrorCode? result, ChatMessageModel? message)> ForwardAsync(ForwardMessageRequest request)
    {
        // A chat the user may not see is answered like one that is not there
        if (!chats.TryGetSession(request.SourceChatId, out var source) || !MaySee(source, request.SenderId))
            return (ErrorCode.MessageNotFound, null);
        if (!chats.TryGetSession(request.ChatId, out var chat))
            return (ErrorCode.ChatNotFound, null);

        if (!permissions.HasIn(request.SenderId, chat, Permission.AttachFiles))
        {
            var (error, message) = await chats.FetchMessageAsync(request.SourceChatId, request.MessageId);
            if (error != null)
                return (error, null);
            if (message is { HasAttachments: true })
                return (ErrorCode.InsufficientPermissions, null);
        }

        return await chats.ForwardMessageAsync(request.ChatId, request.SourceChatId, request.MessageId,
            request.SenderId, request.ClientMessageId);
    }

    private bool MaySee(ChatSessionModel chat, int userId) =>
        (!chat.IsPrivate || chat.MemberIds.Contains(userId)) && permissions.HasIn(userId, chat, Permission.ViewSessions);
}
