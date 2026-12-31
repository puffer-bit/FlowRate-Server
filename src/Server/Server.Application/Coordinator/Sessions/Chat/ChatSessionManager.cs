using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Server.Application.Abstractions.Media;
using Server.Application.Abstractions.Persistence;
using Server.Application.Coordinator.Events;
using Server.Application.Coordinator.Media;
using Server.Application.Coordinator.Users;
using Server.Application.Mappers;
using Server.Core.Models.Coordinator.Settings;
using Server.Core.Models.Media;
using Server.Core.Models.TextChat;
using Server.Core.Models.TextChat.Messages;
using Server.Core.Models.TextChat.Messages.Content;
using Server.Core.Models.User;
using Shared.Enums;
using Shared.Models.DataTransferObjects.ChatSession.Messages;
using Shared.Models.DataTransferObjects.ChatSession.Messages.Commands;
using Shared.Models.DataTransferObjects.ChatSession.Messages.Reactions;
using Shared.Models.Requests.SessionActions.ChatSession;
using Shared.Models.Requests.SessionActions.ChatSession.Models;
using Shared.Models.Requests.SessionActions.Generic.Models;
using Shared.Models.Requests.SessionActions.Generic.Models.SessionData;

namespace Server.Application.Coordinator.Sessions.Chat;

public class ChatSessionManager : IChatSessionManager
{
    private const int MaxPinnedMessages = 100;

    private readonly ILogger _logger;
    private readonly ICoordinatorEventBus _coordinatorEventBus;
    private readonly IChatSessionRepository _chatSessionRepository;
    private readonly IMessagesRepository _messagesRepository;
    private readonly IMediaUploadRepository _mediaUploads;
    private readonly IMediaStorage _mediaStorage;
    private readonly IUserManager _users;
    private readonly IUserRelations _relations;
    private readonly string _coordinatorInstanceId;
    private readonly ChatAttachmentResolver _attachments;
    private readonly ChatAttachmentCopier _attachmentCopier;
    private readonly ChatHistoryReader _history;

    private readonly ConcurrentDictionary<int, ChatSessionModel> _sessions = new();

    // Serializes creation and deletion, so that two chats cannot take the same name
    private readonly AsyncLock _lifecycleLock = new();
    private readonly ChatWriteLocks _writeLocks = new();

    /// <param name="mediaSettings">
    /// The current media settings of the coordinator, which say whether images may go uncompressed.
    /// </param>
    public ChatSessionManager(
        ILogger logger,
        ICoordinatorEventBus coordinatorEventBus,
        IChatSessionRepository chatSessionRepository,
        IMessagesRepository messagesRepository,
        IMediaUploadRepository mediaUploads,
        IMediaStorage mediaStorage,
        IUserManager users,
        IUserRelations relations,
        string coordinatorInstanceId,
        Func<CoordinatorMediaSettings>? mediaSettings = null)
    {
        _logger = logger;
        _coordinatorEventBus = coordinatorEventBus;
        _chatSessionRepository = chatSessionRepository;
        _messagesRepository = messagesRepository;
        _mediaUploads = mediaUploads;
        _mediaStorage = mediaStorage;
        _users = users;
        _relations = relations;
        _coordinatorInstanceId = coordinatorInstanceId;
        mediaSettings ??= () => CoordinatorMediaSettings.Default;
        _attachments = new ChatAttachmentResolver(logger, mediaUploads, mediaStorage, coordinatorInstanceId, mediaSettings);
        _attachmentCopier = new ChatAttachmentCopier(mediaUploads, mediaStorage, coordinatorInstanceId, mediaSettings);
        _history = new ChatHistoryReader(logger, messagesRepository, _writeLocks, _sessions.ContainsKey);
    }

    public async Task LoadAsync()
    {
        foreach (var chat in await _chatSessionRepository.GetByCoordinatorIdAsync(_coordinatorInstanceId))
        {
            chat.SetLastMessage((await _messagesRepository.GetLastMessagesAsync(chat.Id, 1))?.FirstOrDefault());
            _sessions.TryAdd(chat.Id, chat);
        }
    }

    public bool TryGetSession(int sessionId, [NotNullWhen(true)] out ChatSessionModel? session) =>
        _sessions.TryGetValue(sessionId, out session);

    public IReadOnlyCollection<ChatSessionModel> GetAllSessions() => _sessions.Values.ToList();

    public Task<(ErrorCode? result, ChatSessionModel? session)> CreateAsync(CreateSessionModel request, int userId) =>
        _logger.GuardAsync<ChatSessionModel>("creating a chat", async () =>
        {
            using var changing = await _lifecycleLock.EnterAsync();
            var data = request.SessionData as ChatSessionCreateData;
            var kind = data?.Kind ?? ChatKind.ServerChannel;
            var members = (data?.MemberIds ?? []).Append(userId).Distinct().Order().ToArray();
            if (!Enum.IsDefined(kind) || (kind == ChatKind.Direct && members.Length != 2)
                || (kind == ChatKind.Group && members.Length is < 2 or > 100))
                return (ErrorCode.InvalidValue, null);
            if (kind == ChatKind.Direct && _sessions.Values.FirstOrDefault(s =>
                    s.Kind == ChatKind.Direct && s.MemberIds.SetEquals(members)) is { } existing)
                return (null, existing);
            // Who blocked the creator is not brought into a chat with them, and the creator writes to no one they blocked
            if (kind == ChatKind.Direct
                    ? _relations.IsBlockedBetween(members[0], members[1])
                    : kind == ChatKind.Group && members.Any(id => _relations.IsBlocked(id, userId)))
                return (ErrorCode.InsufficientPermissions, null);
            if (kind == ChatKind.ServerChannel && _sessions.Values.Any(s => !s.IsPrivate && s.Name == request.Name))
                return (ErrorCode.NameTaken, null);

            var chat = ChatSessionModel.Create(_coordinatorInstanceId, request.Name, userId);
            if (request.SessionData is ChatSessionCreateData chatData)
            {
                chat.Describe(chatData.Description);
                chat.Configure(new ChatSessionOptions(
                    IsAttachmentsAllowed: chatData.IsAttachmentsAllowed,
                    IsVoiceMessagesAllowed: chatData.IsVoiceMessagesAllowed,
                    IsVideoMessagesAllowed: chatData.IsVideoMessagesAllowed,
                    IsDelayedMessagesAllowed: chatData.IsDelayedMessagesAllowed));
            }

            chat.SetAudience(kind, kind == ChatKind.ServerChannel ? [] : members);
            chat.Id = await _chatSessionRepository.AddAsync(chat);
            _sessions[chat.Id] = chat;

            await _coordinatorEventBus.PublishAsync(new ChatSessionCreatedEvent(chat, userId));
            return (null, chat);
        });

    public Task<ErrorCode?> ChangeSettingsAsync(int sessionId, string name, string? description, int userId) =>
        _logger.GuardAsync($"changing the settings of chat {sessionId}", async () =>
        {
            using var changing = await _lifecycleLock.EnterAsync();
            if (!_sessions.TryGetValue(sessionId, out var chat))
                return ErrorCode.SessionNotFound;
            if (chat.Kind != ChatKind.ServerChannel)
                return ErrorCode.InvalidValue;
            if (_sessions.Values.Any(other => !other.IsPrivate && other.Id != sessionId && other.Name == name))
                return ErrorCode.NameTaken;

            var oldName = chat.Name;
            var oldDescription = chat.Description;
            chat.Rename(name);
            chat.Describe(description);
            try
            {
                await _chatSessionRepository.UpdateAsync(chat);
            }
            catch
            {
                chat.Rename(oldName);
                chat.Describe(oldDescription);
                throw;
            }
            await _coordinatorEventBus.PublishAsync(new ChatSessionReconfiguredEvent(chat, userId));
            return null;
        });

    public Task<ErrorCode?> DeleteAsync(int sessionId, int userId) =>
        _logger.GuardAsync($"deleting chat {sessionId}", async () =>
        {
            using var changing = await _lifecycleLock.EnterAsync();
            if (!_sessions.TryGetValue(sessionId, out var chat))
                return ErrorCode.SessionNotFound;
            if (chat.IsPrivate && (chat.Kind != ChatKind.Group || chat.OwnerUserId != userId))
                return ErrorCode.InsufficientPermissions;

            await _chatSessionRepository.RemoveAsync(sessionId);
            _sessions.TryRemove(sessionId, out _);
            _writeLocks.Forget(sessionId);

            await _coordinatorEventBus.PublishAsync(new ChatSessionDeletedEvent(sessionId, userId));
            await DeleteMediaAsync(() => _mediaUploads.RemoveByChatAsync(sessionId));
            if (AvatarAddress.UploadIdOf(chat.AvatarUrl) is { } avatarId)
                await DeleteMediaAsync(async () =>
                {
                    await _mediaUploads.RemoveAsync(avatarId);
                    return [avatarId];
                });
            return null;
        });

    public Task<ErrorCode?> ChangeGroupAsync(int sessionId, string name, int[] memberIds, int ownerId, int userId,
        bool leave) =>
        _logger.GuardAsync($"changing group {sessionId}", async () =>
        {
            using var changing = await _lifecycleLock.EnterAsync();
            using var writing = await _writeLocks.EnterAsync(sessionId);
            if (!_sessions.TryGetValue(sessionId, out var chat) || chat.Kind != ChatKind.Group)
                return ErrorCode.ChatNotFound;
            if (!chat.MemberIds.Contains(userId)) return ErrorCode.InsufficientPermissions;
            var members = leave ? chat.MemberIds.Where(id => id != userId).ToArray() : memberIds.Distinct().ToArray();
            if (leave && chat.OwnerUserId == userId) return ErrorCode.Conflict;
            if (!leave && chat.OwnerUserId != userId) return ErrorCode.InsufficientPermissions;
            if (members.Length is < 1 or > 100 || !members.Contains(leave ? chat.OwnerUserId : ownerId))
                return ErrorCode.InvalidValue;
            if (members.Except(chat.MemberIds).Any(id => _relations.IsBlocked(id, userId)))
                return ErrorCode.InsufficientPermissions;
            var changed = new ChatSessionModel(chat.Id, chat.CoordinatorInstanceId, leave ? chat.Name : name,
                chat.CreatorUserId, leave ? chat.OwnerUserId : ownerId, chat.Options,
                chat.Description, chat.AvatarUrl, chat.IsArchived);
            changed.SetAudience(ChatKind.Group, members);
            changed.SetLastMessage(chat.LastMessage);
            var now = DateTimeOffset.UtcNow;
            var messages = members.Except(chat.MemberIds).Order().Select(id =>
                ChatMessageModel.CreateSystem(sessionId, new ChatSystemContentModel
                {
                    Kind = ChatSystemEventKind.MemberAdded, ActorUserId = userId, SubjectUserId = id
                }, now)).Concat(chat.MemberIds.Except(members).Order().Select(id =>
                ChatMessageModel.CreateSystem(sessionId, new ChatSystemContentModel
                {
                    Kind = leave ? ChatSystemEventKind.MemberLeft : ChatSystemEventKind.MemberRemoved,
                    ActorUserId = userId, SubjectUserId = id
                }, now))).ToList();
            var stored = await _chatSessionRepository.UpdateWithSystemMessagesAsync(changed, messages);
            chat.SetAudience(ChatKind.Group, members);
            chat.Rename(changed.Name);
            chat.ChangeAdmin(changed.OwnerUserId);
            // Revoke removed members before delivering any of the new messages.
            await _coordinatorEventBus.PublishAsync(new ChatSessionReconfiguredEvent(chat, userId));
            foreach (var message in stored)
                await PublishAddedMessageAsync(chat, message, userId);
            return null;
        });

    public Task<(ErrorCode? result, string? previousAvatarUrl)> SetGroupAvatarAsync(int sessionId, string? avatarUrl,
        int userId) =>
        _logger.GuardAsync<string>($"changing the picture of group {sessionId}", async () =>
        {
            using var changing = await _lifecycleLock.EnterAsync();
            if (!_sessions.TryGetValue(sessionId, out var chat) || chat.Kind != ChatKind.Group)
                return (ErrorCode.ChatNotFound, null);
            if (chat.OwnerUserId != userId)
                return (ErrorCode.InsufficientPermissions, null);

            var previous = chat.AvatarUrl;
            chat.SetAvatar(avatarUrl);
            try
            {
                await _chatSessionRepository.UpdateAsync(chat);
            }
            catch
            {
                chat.SetAvatar(previous);
                throw;
            }
            await _coordinatorEventBus.PublishAsync(new ChatSessionReconfiguredEvent(chat, userId));
            return (null, previous);
        });

    public Task<(ErrorCode? result, ChatHistoryPage? page)> FetchMessagesBeforeAsync(int sessionId,
        int? beforeMessageId, int take) => _history.BeforeAsync(sessionId, beforeMessageId, take);

    public Task<(ErrorCode? result, ChatChanges? changes)> FetchChangesAsync(int sessionId, long afterRevision,
        int take) => _history.ChangesAsync(sessionId, afterRevision, take);

    public Task<(ErrorCode? result, ChatMessageModel? message)> FetchMessageAsync(int sessionId, int messageId) =>
        _history.MessageAsync(sessionId, messageId);

    public Task<(ErrorCode? result, ChatHistoryPage? page)> FetchPinnedAsync(int sessionId) =>
        _history.PinnedAsync(sessionId);

    public Task<(ErrorCode? result, ChatHistoryWindow? window)> FetchWindowAsync(int sessionId, int messageId,
        ChatHistoryDirection direction, int take) => _history.WindowAsync(sessionId, messageId, direction, take);

    public async Task<ErrorCode?> AddMessageAsync(int sessionId, NewChatMessageModel message, int senderUserId)
        => (await AddMessageWithResultAsync(sessionId, message, senderUserId)).result;

    public Task<(ErrorCode? result, ChatMessageModel? message)> AddMessageWithResultAsync(int sessionId,
        NewChatMessageModel message, int senderUserId) =>
        _logger.GuardAsync<ChatMessageModel>("adding a chat message", async () =>
        {
            if (!_sessions.TryGetValue(sessionId, out var chat))
                return (ErrorCode.ChatNotFound, null);

            // A repeat is answered before its uploads are looked at: the first copy took them already
            if (await FindSentAsync(sessionId, message.ClientMessageId, senderUserId) is { } sent)
                return (null, sent);

            if (!chat.CanPost)
                return (ErrorCode.ChatReadOnly, null);
            if (await IsPeerDeletedAsync(chat, senderUserId))
                return (ErrorCode.UserNotFound, null);

            var command = ChatCommandRequest.Parse(message.TextContent?.Text);
            if (command is { IsValid: false }) return (ErrorCode.InvalidValue, null);

            var (attachmentsResult, images, files) = await _attachments.ResolveAsync(chat, message, senderUserId);
            if (attachmentsResult != null)
                return (attachmentsResult, null);

            var messageModel = message.ToModel(senderUserId, DateTimeOffset.UtcNow, images, files);
            if (command != null) messageModel.ExecuteCommand(command.ToModel());

            if (message.ReplyToMessageId is { } replyToMessageId)
            {
                var repliedMessage = await _messagesRepository.GetOfChatAsync(sessionId, replyToMessageId);
                if (repliedMessage == null)
                    return (ErrorCode.ReplyTargetNotFound, null);

                messageModel.ReplyTo(repliedMessage);
            }

            return await StoreNewAsync(chat, messageModel);
        });

    public Task<(ErrorCode? result, ChatMessageModel? message)> ForwardMessageAsync(int sessionId, int sourceSessionId,
        int messageId, int userId, Guid? clientMessageId = null) =>
        _logger.GuardAsync<ChatMessageModel>("forwarding a chat message", async () =>
        {
            if (!_sessions.TryGetValue(sessionId, out var chat))
                return (ErrorCode.ChatNotFound, null);
            if (await FindSentAsync(sessionId, clientMessageId, userId) is { } sent)
                return (null, sent);

            if (!chat.CanPost)
                return (ErrorCode.ChatReadOnly, null);
            if (await IsPeerDeletedAsync(chat, userId))
                return (ErrorCode.UserNotFound, null);
            // Checked again when the message is stored; here it saves copying the files for nothing
            if (!MayWrite(chat, userId))
                return (ErrorCode.InsufficientPermissions, null);

            var source = await _messagesRepository.GetOfChatAsync(sourceSessionId, messageId);
            if (source == null || source.IsDeleted)
                return (ErrorCode.MessageNotFound, null);
            if (!source.CanBeForwarded)
                return (ErrorCode.InsufficientPermissions, null);
            if (source.HasAttachments && !chat.Options.IsAttachmentsAllowed)
                return (ErrorCode.AttachmentsNotAllowed, null);

            var (copyResult, images, files) = await _attachmentCopier.CopyAsync(source, sessionId, userId);
            if (copyResult != null)
                return (copyResult, null);

            try
            {
                return await StoreNewAsync(chat,
                    source.Forward(sessionId, userId, DateTimeOffset.UtcNow, images, files, clientMessageId));
            }
            finally
            {
                // The message may not have been stored, or a copy of it was stored first
                await _attachmentCopier.RemoveUnattachedAsync(images, files);
            }
        });

    /// <summary>Stores a new message and tells about it.</summary>
    /// <returns>Why it was not stored, or the message; the earlier one when a copy of it was stored first.</returns>
    private async Task<(ErrorCode? result, ChatMessageModel? message)> StoreNewAsync(ChatSessionModel chat,
        ChatMessageModel message)
    {
        using var writing = await _writeLocks.EnterAsync(chat.Id);
        if (!MayWrite(chat, message.SenderUserId))
            return (ErrorCode.InsufficientPermissions, null);
        // Two copies of one message may have raced to the lock
        if (await FindSentAsync(chat.Id, message.ClientMessageId, message.SenderUserId) is { } raced)
            return (null, raced);

        ChatMessageModel stored;
        try
        {
            stored = await _messagesRepository.AddAsync(message);
        }
        catch (MediaUploadUnavailableException)
        {
            return (ErrorCode.AttachmentNotReady, null);
        }
        await PublishAddedMessageAsync(chat, stored, message.SenderUserId);
        return (null, stored);
    }

    /// <summary>Server-only entry point for the call lifecycle; never exposed as a client command.</summary>
    public Task<ErrorCode?> AddCallSystemMessageAsync(int sessionId, ChatSystemContent content) =>
        _logger.GuardAsync("adding a call system message", async () =>
        {
            if (!content.IsValid() || content.Kind is not (ChatSystemEventKind.CallStarted or ChatSystemEventKind.CallEnded))
                return ErrorCode.InvalidValue;

            using var writing = await _writeLocks.EnterAsync(sessionId);
            if (!_sessions.TryGetValue(sessionId, out var chat)) return ErrorCode.ChatNotFound;
            var message = ChatMessageModel.CreateSystem(sessionId, content.ToModel(), DateTimeOffset.UtcNow);
            var stored = await _messagesRepository.AddAsync(message);
            await PublishAddedMessageAsync(chat, stored, content.ActorUserId ?? UserModel.SystemUserId);
            return null;
        });

    public Task<ErrorCode?> SetPinnedAsync(int sessionId, int messageId, bool pinned, int userId) =>
        ChangeMessageAsync("pinning a chat message", sessionId, messageId, userId, async message =>
        {
            if (message.IsSystem) return (ErrorCode.InsufficientPermissions, false);
            if (message.IsPinned == pinned) return (null, false);
            // Bound the independently loaded list of pins.
            if (pinned && await _messagesRepository.CountPinnedAsync(sessionId) >= MaxPinnedMessages)
                return (ErrorCode.InvalidRequest, false);
            message.SetPinned(pinned, userId, DateTimeOffset.UtcNow);
            return (null, true);
        });

    public async Task<ErrorCode?> SetReactionAsync(int sessionId, int messageId, string emoji, bool isAdded, int userId)
    {
        if (!ChatReactionEmoji.IsSupported(emoji))
            return ErrorCode.InvalidRequest;

        return await ChangeMessageAsync("setting a chat reaction", sessionId, messageId, userId, message =>
            Task.FromResult<(ErrorCode?, bool)>(message.IsSystem || message.IsReadOnly
                ? (ErrorCode.InsufficientPermissions, false)
                : (null, isAdded
                    ? message.AddReaction(userId, emoji, DateTimeOffset.UtcNow)
                    : message.RemoveReaction(userId, emoji))));
    }

    public Task<ErrorCode?> EditMessageAsync(int sessionId, int messageId, string text, int userId,
        bool? isLinkPreviewDisabled = null) =>
        ChangeMessageAsync("editing a chat message", sessionId, messageId, userId, message =>
        {
            var error = message.Edit(userId, text, DateTimeOffset.UtcNow, isLinkPreviewDisabled);
            return Task.FromResult((error, error == null));
        });

    public Task SetLinkPreviewAsync(int sessionId, int messageId, ChatLinkPreviewModel preview) =>
        _logger.GuardAsync("adding a link preview to a chat message", async () =>
        {
            if (!_sessions.TryGetValue(sessionId, out var chat))
                return ErrorCode.ChatNotFound;

            using var writing = await _writeLocks.EnterAsync(sessionId);
            var message = await _messagesRepository.GetOfChatAsync(sessionId, messageId);
            // Not a change of the chat itself: its last message is only shown by its text
            if (message != null && message.SetLinkPreview(preview))
                await StoreChangeAsync(chat, message, reconfiguredBy: null);
            return null;
        });

    public Task<ErrorCode?> DeleteMessageAsync(int sessionId, int messageId, int userId,
        Func<int, Task<bool>>? mayDeleteOthersOf = null) =>
        _logger.GuardAsync("deleting a chat message", async () =>
        {
            if (!_sessions.TryGetValue(sessionId, out var chat))
                return ErrorCode.ChatNotFound;

            using var writing = await _writeLocks.EnterAsync(sessionId);
            var message = await _messagesRepository.GetOfChatAsync(sessionId, messageId);
            if (message == null || message.IsDeleted)
                return ErrorCode.MessageNotFound;

            if (message.IsSystem || !chat.CanDeleteMessage(message, userId)
                && (mayDeleteOthersOf == null || !await mayDeleteOthersOf(message.SenderUserId)))
                return ErrorCode.InsufficientPermissions;

            var revision = await _messagesRepository.DeleteAsync(messageId);
            if (revision == null)
                return ErrorCode.MessageNotFound;

            if (chat.LastMessage?.Id == messageId)
            {
                chat.SetLastMessage((await _messagesRepository.GetLastMessagesAsync(sessionId, 1))?.FirstOrDefault());
                await _coordinatorEventBus.PublishAsync(new ChatSessionReconfiguredEvent(chat, userId));
            }
            await _coordinatorEventBus.PublishAsync(
                new ChatSessionMessageDeletedEvent(sessionId, messageId, revision.Value));
            await DeleteMediaAsync(() => _mediaUploads.RemoveByMessageAsync(messageId));
            return null;
        });

    /// <summary>
    /// Changes a message for a user. The same rules hold for every change: the chat takes messages, the user is a
    /// member of it when it is private, and the message is there.
    /// </summary>
    /// <param name="change">Changes the message, or says why it may not; false when there is nothing to save.</param>
    private Task<ErrorCode?> ChangeMessageAsync(string action, int sessionId, int messageId, int userId,
        Func<ChatMessageModel, Task<(ErrorCode? error, bool isChanged)>> change) =>
        _logger.GuardAsync(action, async () =>
        {
            if (!_sessions.TryGetValue(sessionId, out var chat))
                return ErrorCode.ChatNotFound;
            if (!chat.CanPost)
                return ErrorCode.ChatReadOnly;

            using var writing = await _writeLocks.EnterAsync(sessionId);
            if (!MayWrite(chat, userId))
                return ErrorCode.InsufficientPermissions;
            var message = await _messagesRepository.GetOfChatAsync(sessionId, messageId);
            if (message == null || message.IsDeleted)
                return ErrorCode.MessageNotFound;

            var (error, isChanged) = await change(message);
            if (error != null || !isChanged)
                return error;

            await StoreChangeAsync(chat, message, userId);
            return null;
        });

    /// <summary>Saves a changed message and tells about it. The write lock of the chat is held.</summary>
    /// <param name="reconfiguredBy">
    /// Who changed the chat with it, when it is the last message; null when that is no change of the chat.
    /// </param>
    private async Task StoreChangeAsync(ChatSessionModel chat, ChatMessageModel message, int? reconfiguredBy)
    {
        message.MarkChanged(await _messagesRepository.UpdateAsync(message));
        if (chat.LastMessage?.Id == message.Id)
        {
            chat.SetLastMessage(message);
            // The chat may have been deleted meanwhile
            if (reconfiguredBy is { } userId && _sessions.ContainsKey(chat.Id))
                await _coordinatorEventBus.PublishAsync(new ChatSessionReconfiguredEvent(chat, userId));
        }
        await _coordinatorEventBus.PublishAsync(new ChatSessionMessageEditedEvent(chat.Id, message));
    }

    private async Task PublishAddedMessageAsync(ChatSessionModel chat, ChatMessageModel message, int actorUserId)
    {
        chat.SetLastMessage(message);
        await _coordinatorEventBus.PublishAsync(new ChatSessionReconfiguredEvent(chat, actorUserId));
        await _coordinatorEventBus.PublishAsync(new ChatSessionMessageAddedEvent(chat.Id, message));
    }

    // In a direct chat a block closes it to both, for changes of old messages too: an edit says something as well
    private bool MayWrite(ChatSessionModel chat, int userId) =>
        (!chat.IsPrivate || chat.MemberIds.Contains(userId))
        && (chat.Kind != ChatKind.Direct
            || !chat.MemberIds.Any(id => id != userId && _relations.IsBlockedBetween(userId, id)));

    /// <summary>The message as it was stored, when the author sent it to the chat before.</summary>
    private async Task<ChatMessageModel?> FindSentAsync(int sessionId, Guid? clientMessageId, int senderUserId) =>
        clientMessageId is { } id
            ? await _messagesRepository.GetByClientMessageIdAsync(sessionId, senderUserId, id)
            : null;

    // A direct chat stays with a deleted member, and nobody is left to read what is sent to it
    private async Task<bool> IsPeerDeletedAsync(ChatSessionModel chat, int senderUserId) =>
        chat.Kind == ChatKind.Direct
        && await _users.GetUserAsync(chat.MemberIds.FirstOrDefault(id => id != senderUserId)) == null;

    private async Task DeleteMediaAsync(Func<Task<IReadOnlyList<string>>> removeUploads)
    {
        try
        {
            foreach (var id in await removeUploads())
                await _mediaStorage.DeleteAsync(id);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Deleting the files of removed messages failed.");
        }
    }
}
