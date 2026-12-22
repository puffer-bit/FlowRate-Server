using Microsoft.Extensions.Logging;
using Server.Application.Abstractions.Persistence;
using Server.Core.Models.TextChat.Messages;
using Shared.Enums;
using Shared.Models.Requests.SessionActions.ChatSession;
using Shared.Validation;

namespace Server.Application.Coordinator.Sessions.Chat;

/// <summary>Reads the messages of the chats of one coordinator.</summary>
/// <param name="hasChat">Message ids are shared by all coordinators, so a chat must be one of this coordinator.</param>
internal sealed class ChatHistoryReader(
    ILogger logger,
    IMessagesRepository messages,
    ChatWriteLocks writeLocks,
    Func<int, bool> hasChat)
{
    // A client further behind than this loads the chat anew
    private const int ChangesResetThreshold = 500;

    public Task<(ErrorCode? result, ChatHistoryPage? page)> BeforeAsync(int chatId, int? beforeMessageId, int take) =>
        logger.GuardAsync<ChatHistoryPage>("fetching chat messages", async () =>
        {
            if (!hasChat(chatId))
                return (ErrorCode.ChatNotFound, null);

            var revision = await messages.GetRevisionAsync(chatId);
            return (null, new ChatHistoryPage(await messages.GetBeforeAsync(chatId, beforeMessageId, take), revision));
        });

    public Task<(ErrorCode? result, ChatChanges? changes)> ChangesAsync(int chatId, long afterRevision, int take) =>
        logger.GuardAsync<ChatChanges>("fetching chat changes", async () =>
        {
            if (!hasChat(chatId))
                return (ErrorCode.ChatNotFound, null);

            return (null, await messages.GetChangesAsync(chatId, afterRevision, take, ChangesResetThreshold));
        });

    public Task<(ErrorCode? result, ChatMessageModel? message)> MessageAsync(int chatId, int messageId) =>
        logger.GuardAsync<ChatMessageModel>("fetching a chat message", async () =>
            hasChat(chatId) && await messages.GetOfChatAsync(chatId, messageId) is { } message
                ? (null, message)
                : (ErrorCode.MessageNotFound, null));

    public Task<(ErrorCode? result, ChatHistoryPage? page)> PinnedAsync(int chatId) =>
        logger.GuardAsync<ChatHistoryPage>("fetching pinned messages", async () =>
        {
            if (!hasChat(chatId))
                return (ErrorCode.ChatNotFound, null);

            using var writing = await writeLocks.EnterAsync(chatId);
            var revision = await messages.GetRevisionAsync(chatId);
            return (null, new ChatHistoryPage(await messages.GetPinnedAsync(chatId), revision));
        });

    public Task<(ErrorCode? result, ChatHistoryWindow? window)> WindowAsync(int chatId, int messageId,
        ChatHistoryDirection direction, int take) =>
        logger.GuardAsync<ChatHistoryWindow>("fetching a chat history window", async () =>
        {
            if (!hasChat(chatId))
                return (ErrorCode.ChatNotFound, null);
            if (take < 1 || take > Limits.ChatHistoryMaxTake || !Enum.IsDefined(direction))
                return (ErrorCode.InvalidRequest, null);

            using var writing = await writeLocks.EnterAsync(chatId);
            // A soft-deleted boundary still allows before/after pagination, but cannot be opened.
            var anchor = await messages.GetOfChatAsync(chatId, messageId);
            if (anchor == null || (anchor.IsDeleted && direction == ChatHistoryDirection.Around))
                return (ErrorCode.MessageNotFound, null);
            var revision = await messages.GetRevisionAsync(chatId);
            // One message more than asked says whether there are more on that side, with no query of its own
            List<ChatMessageModel> page;
            bool older, newer;
            switch (direction)
            {
                case ChatHistoryDirection.Before:
                    (page, older) = TrimFirst(await messages.GetBeforeAsync(chatId, messageId, take + 1), take);
                    newer = (await messages.GetAfterAsync(chatId,
                        page.Count > 0 ? page[^1].Id : messageId, 1)).Count > 0;
                    break;
                case ChatHistoryDirection.After:
                    (page, newer) = TrimLast(await messages.GetAfterAsync(chatId, messageId, take + 1), take);
                    older = (await messages.GetBeforeAsync(chatId,
                        page.Count > 0 ? page[0].Id : messageId, 1)).Count > 0;
                    break;
                default:
                    (page, older) = TrimFirst(
                        await messages.GetBeforeAsync(chatId, messageId, take / 2 + 1), take / 2);
                    page.Add(anchor);
                    var afterTake = take - take / 2 - 1;
                    (var after, newer) = TrimLast(
                        await messages.GetAfterAsync(chatId, messageId, afterTake + 1), afterTake);
                    page.AddRange(after);
                    break;
            }
            return (null, new ChatHistoryWindow(page, revision, older, newer));
        });

    /// <summary>Drops the oldest message of one more than <paramref name="take"/>, telling whether it was there.</summary>
    private static (List<ChatMessageModel> messages, bool more) TrimFirst(List<ChatMessageModel> messages, int take)
    {
        if (messages.Count <= take)
            return (messages, false);
        messages.RemoveRange(0, messages.Count - take);
        return (messages, true);
    }

    /// <summary>Drops the newest message of one more than <paramref name="take"/>, telling whether it was there.</summary>
    private static (List<ChatMessageModel> messages, bool more) TrimLast(List<ChatMessageModel> messages, int take)
    {
        if (messages.Count <= take)
            return (messages, false);
        messages.RemoveRange(take, messages.Count - take);
        return (messages, true);
    }
}
