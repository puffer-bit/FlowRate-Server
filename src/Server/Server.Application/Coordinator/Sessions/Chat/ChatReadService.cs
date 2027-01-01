using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Server.Application.Abstractions.Persistence;
using Server.Application.Coordinator.Events;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Users;
using Server.Application.Mappers;
using Server.Core.Models.TextChat;
using Shared.Enums;
using Shared.Models.DataTransferObjects.ChatSession;
using Shared.Models.DataTransferObjects.ChatSession.Messages.Mentions;
using Shared.Models.Notifications.SessionInfo;

namespace Server.Application.Coordinator.Sessions.Chat;

/// <summary>
/// Who of the chat's audience is connected now, and whether a user may see a chat at all.
/// </summary>
public interface IChatReadAudience
{
    bool CanView(int userId, int chatId);

    IReadOnlyList<int> ConnectedViewers(int chatId);
}

/// <summary>
/// Read positions and unread counts of every chat; in direct chats and groups also read receipts: the peer
/// position, live <see cref="ChatPeerReadNotification"/>s and who read a message of the author and when.
/// The counts are the server's alone: whenever a message arrives, is edited or deleted, the connected users it
/// changes the counts of get theirs as <see cref="ChatReadStateChangedNotification"/>.
/// The messages of users someone blocked are left out of their counts.
/// A user without a position in a chat starts at its last message: a new user, a new member of a group or one
/// who just got a channel does not get its whole history as unread.
/// </summary>
public sealed class ChatReadService :
    IEventHandler<ChatSessionMessageAddedEvent>,
    IEventHandler<ChatSessionMessageEditedEvent>,
    IEventHandler<ChatSessionMessageDeletedEvent>,
    IEventHandler<ChatSessionCreatedEvent>,
    IEventHandler<ChatSessionReconfiguredEvent>
{
    private readonly ILogger _logger;
    private readonly IChatReadStateRepository _repository;
    private readonly IMessageSender _messageSender;
    private readonly TimeProvider _time;

    private readonly IChatSessionManager _chats;
    private readonly IChatReadAudience _audience;
    private readonly IUserRelations _relations;
    // The members of each direct chat and group as last seen, to find the new ones
    private readonly ConcurrentDictionary<int, int[]> _members = new();

    public ChatReadService(ILogger logger, IChatReadStateRepository repository, IMessageSender messageSender,
        IChatSessionManager chats, IChatReadAudience audience, IUserRelations relations, TimeProvider? time = null)
    {
        _logger = logger;
        _repository = repository;
        _messageSender = messageSender;
        _time = time ?? TimeProvider.System;
        _chats = chats;
        _audience = audience;
        _relations = relations;
        foreach (var chat in chats.GetAllSessions())
            _members[chat.Id] = chat.MemberIds.ToArray();
    }

    public async Task<List<ChatReadState>> GetStatesAsync(int userId, CancellationToken ct = default)
    {
        var chats = _chats.GetAllSessions()
            .Where(chat => _audience.CanView(userId, chat.Id))
            .ToList();
        var positions = await StartUserAsync(userId, chats, ct);
        var receiptChats = chats.Where(chat => HasReceipts(chat, userId)).Select(chat => chat.Id).ToList();
        var peers = receiptChats.Count == 0
            ? new Dictionary<int, int>()
            : await _repository.GetPeerPositionsAsync(userId, receiptChats, ct);

        var states = new List<ChatReadState>();
        foreach (var chat in chats)
        {
            states.Add(await StateOfAsync(userId, chat.Id, positions.GetValueOrDefault(chat.Id),
                peers.GetValueOrDefault(chat.Id), ct));
        }

        return states;
    }

    public async Task<(ErrorCode? result, ChatReadState? state)> MarkReadAsync(int userId, int chatId,
        int messageId, CancellationToken ct = default)
    {
        if (!_chats.TryGetSession(chatId, out var chat))
            return (ErrorCode.ChatNotFound, null);

        var lastMessageId = await _repository.GetLastMessageIdAsync(chatId, ct);
        var move = await MoveAsync(userId, chatId, chat, Math.Min(messageId, lastMessageId), ct);

        var peer = 0;
        if (HasReceipts(chat, userId))
            peer = (await _repository.GetPeerPositionsAsync(userId, [chatId], ct)).GetValueOrDefault(chatId);

        var state = await StateOfAsync(userId, chatId, move.Position, peer, ct);
        _messageSender.SendMessageByUserId(userId, new ChatReadStateChangedNotification(state.ToDto()));
        return (null, state);
    }

    /// <summary>Sends the user the states that are no longer as <paramref name="before"/>.</summary>
    public async Task SendChangedAsync(int userId, IReadOnlyCollection<ChatReadState> before,
        CancellationToken ct = default)
    {
        try
        {
            foreach (var state in (await GetStatesAsync(userId, ct)).Except(before))
                _messageSender.SendMessageByUserId(userId, new ChatReadStateChangedNotification(state.ToDto()));
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Recounting the unread messages of user {UserId} failed.", userId);
        }
    }

    /// <summary>Who of the other members has read a message of <paramref name="userId"/>, and when.</summary>
    public async Task<(ErrorCode? result, IReadOnlyList<ChatMessageReader>? readers)> GetReadersAsync(int userId,
        int chatId, int messageId, CancellationToken ct = default)
    {
        if (!_chats.TryGetSession(chatId, out var chat))
            return (ErrorCode.ChatNotFound, null);
        if (chat.Kind == ChatKind.ServerChannel)
            return (ErrorCode.WrongSessionType, null);

        var target = await _repository.GetTargetAsync(chatId, messageId, ct);
        if (target == null || target.IsDeleted)
            return (ErrorCode.MessageNotFound, null);
        if (target.IsSystem || target.SenderUserId != userId)
            return (ErrorCode.NotMessageAuthor, null);

        return (null, await _repository.GetReadersAsync(chatId, messageId, userId, ct));
    }

    public async Task HandleAsync(ChatSessionMessageAddedEvent evt, CancellationToken ct = default)
    {
        if (evt.Message.IsSystem || !_chats.TryGetSession(evt.ChatId, out var chat))
            return;

        try
        {
            // Writing in a chat means having read it up to there
            await MoveAsync(evt.Message.SenderUserId, evt.ChatId, chat, evt.Message.Id, ct);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Moving the read position of user {UserId} in chat {ChatId} failed.",
                evt.Message.SenderUserId, evt.ChatId);
        }

        // Who never had a position starts right before it: the message itself is new to them
        await RecountAsync(chat, evt.Message.Id, evt.Message.SenderUserId, evt.Message.Id - 1, ct);
    }

    public async Task HandleAsync(ChatSessionMessageEditedEvent evt, CancellationToken ct = default)
    {
        // An edit can add or take away a mention
        if (evt.Message.IsSystem || !_chats.TryGetSession(evt.ChatId, out var chat))
            return;
        await RecountAsync(chat, evt.Message.Id, evt.Message.SenderUserId, null, ct);
    }

    public async Task HandleAsync(ChatSessionMessageDeletedEvent evt, CancellationToken ct = default)
    {
        if (!_chats.TryGetSession(evt.ChatId, out var chat))
            return;
        await RecountAsync(chat, evt.MessageId, null, null, ct);
    }

    public Task HandleAsync(ChatSessionCreatedEvent evt, CancellationToken ct = default) =>
        StartMembersAsync(evt.Session, ct);

    public Task HandleAsync(ChatSessionReconfiguredEvent evt, CancellationToken ct = default) =>
        StartMembersAsync(evt.Session, ct);

    /// <summary>
    /// New members of a direct chat or a group start at its last message. A new message also reconfigures the
    /// chat right before it is announced, so only a change of the members may set positions, never a new
    /// message.
    /// </summary>
    private async Task StartMembersAsync(ChatSessionModel chat, CancellationToken ct)
    {
        var members = chat.MemberIds.ToArray();
        var previous = _members.GetValueOrDefault(chat.Id) ?? [];
        _members[chat.Id] = members;
        if (chat.Kind == ChatKind.ServerChannel)
            return;
        var added = members.Except(previous).ToList();
        if (added.Count == 0)
            return;

        try
        {
            var last = await _repository.GetLastMessageIdAsync(chat.Id, ct);
            await _repository.StartChatAsync(chat.Id, added, last, ct);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Starting the read positions of the new members of chat {ChatId} failed.",
                chat.Id);
        }
    }

    /// <summary>
    /// The positions of the user in the chats, starting the missing ones at the last message of their chat.
    /// </summary>
    private async Task<IReadOnlyDictionary<int, int>> StartUserAsync(int userId, List<ChatSessionModel> chats,
        CancellationToken ct)
    {
        var positions = await _repository.GetPositionsAsync(userId, ct);
        var missing = chats.Select(chat => chat.Id).Where(id => !positions.ContainsKey(id)).ToList();
        if (missing.Count == 0)
            return positions;

        var starts = await _repository.GetLastMessageIdsAsync(missing, ct);
        var all = new Dictionary<int, int>(positions);
        var added = new Dictionary<int, int>();
        foreach (var chatId in missing)
            added[chatId] = all[chatId] = starts.GetValueOrDefault(chatId);
        await _repository.StartUserAsync(userId, added, ct);
        return all;
    }

    /// <summary>
    /// Sends the new counts to the connected viewers the message is unread for. Those without a position get one
    /// at <paramref name="start"/>, or at the last message of the chat when it is null.
    /// </summary>
    private async Task RecountAsync(ChatSessionModel chat, int messageId, int? exceptUserId, int? start,
        CancellationToken ct)
    {
        var users = _audience.ConnectedViewers(chat.Id).Where(id => id != exceptUserId).Distinct().ToList();
        if (users.Count == 0)
            return;

        try
        {
            var positions = new Dictionary<int, int>(await _repository.GetChatPositionsAsync(chat.Id, users, ct));
            var missing = users.Where(id => !positions.ContainsKey(id)).ToList();
            if (missing.Count > 0)
            {
                var position = start ?? await _repository.GetLastMessageIdAsync(chat.Id, ct);
                await _repository.StartChatAsync(chat.Id, missing, position, ct);
                foreach (var userId in missing)
                    positions[userId] = position;
            }

            foreach (var (userId, position) in positions)
            {
                if (position >= messageId)
                    continue;
                var peer = HasReceipts(chat, userId)
                    ? (await _repository.GetPeerPositionsAsync(userId, [chat.Id], ct)).GetValueOrDefault(chat.Id)
                    : 0;
                var state = await StateOfAsync(userId, chat.Id, position, peer, ct);
                _messageSender.SendMessageByUserId(userId, new ChatReadStateChangedNotification(state.ToDto()));
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Recounting the unread messages of chat {ChatId} failed.", chat.Id);
        }
    }

    private async Task<ChatReadMove> MoveAsync(int userId, int chatId, ChatSessionModel chat, int messageId,
        CancellationToken ct)
    {
        var receipts = chat.Kind != ChatKind.ServerChannel;
        var now = _time.GetUtcNow();
        var move = await _repository.MoveAsync(userId, chatId, messageId, receipts ? now : null, ct);

        if (receipts && move.Moved)
        {
            var others = chat.MemberIds.Where(id => id != userId).ToList();
            if (others.Count > 0)
                _messageSender.BroadcastMessage(others,
                    new ChatPeerReadNotification(chatId, userId, move.Position, now));
        }

        return move;
    }

    private static bool HasReceipts(ChatSessionModel chat, int userId) =>
        chat.Kind != ChatKind.ServerChannel && chat.MemberIds.Contains(userId);

    private async Task<ChatReadState> StateOfAsync(int userId, int chatId, int position, int peerPosition,
        CancellationToken ct)
    {
        var unread = await _repository.GetUnreadAsync(chatId, userId, position, ChatReadStateDTO.MaxCount,
            BlockedBy(userId), ct);
        var mentions = unread.Count(message => !message.IsForwarded && Mentions(message.Text, userId));
        return new ChatReadState(chatId, position, unread.Count, mentions, peerPosition);
    }

    private int[] BlockedBy(int userId) =>
        _relations.Of(userId).Where(relation => relation.IsBlocked).Select(relation => relation.TargetUserId).ToArray();

    private static bool Mentions(string? text, int userId) =>
        ChatMentions.Find(text).Any(token => token.Kind == ChatMentionKind.Everyone
                                             || (token.Kind == ChatMentionKind.User && token.UserId == userId));
}
