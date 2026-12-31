using Server.Application.Coordinator.Users;
using Shared.Models.DataTransferObjects.ChatSession.Messages;
using Shared.Models.DataTransferObjects.ChatSession.Messages.Commands;
using Shared.Models.DataTransferObjects.ChatSession.Messages.Content;
using Shared.Models.Requests.SessionActions.ChatSession.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Server.Application.Coordinator.Events;
using Server.Application.Coordinator.Sessions.Chat;
using Server.Application.Tests.Fakes;
using Server.Application.Mappers;
using Server.Core.Models.TextChat.Messages;
using Server.Core.Models.TextChat.Messages.Content;
using Server.Core.Models.User;
using Shared.Enums;
using Shared.Models.Requests.SessionActions.Generic.Models;
using Shared.Models.Requests.SessionActions.Generic.Models.SessionData;
using Server.Application.Abstractions.Persistence;
using Server.Application.Abstractions.Media;

namespace Server.Application.Tests.Coordinator;

public class ChatSessionManagerTests
{
    private const int AuthorId = 1;

    private readonly Mock<IChatSessionRepository> _chats = new();
    private readonly Mock<IMessagesRepository> _messages = new();
    private readonly RecordingEventBus _events = new();
    private readonly Dictionary<int, ChatMessageModel> _storedMessages = new();
    private readonly Mock<IUserManager> _users = new();
    private readonly TestRelations _relations = new();
    private readonly ChatSessionManager _manager;
    private int _nextChatId = 100;

    public ChatSessionManagerTests()
    {
        _chats.Setup(r => r.AddAsync(It.IsAny<Core.Models.TextChat.ChatSessionModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _nextChatId++);
        _chats.Setup(r => r.UpdateWithSystemMessagesAsync(It.IsAny<Core.Models.TextChat.ChatSessionModel>(),
                It.IsAny<IReadOnlyList<ChatMessageModel>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Core.Models.TextChat.ChatSessionModel _, IReadOnlyList<ChatMessageModel> messages, CancellationToken _) =>
            {
                foreach (var message in messages)
                {
                    message.Id = _storedMessages.Count + 1;
                    message.MarkChanged(message.Id);
                    _storedMessages[message.Id] = message;
                }
                return messages;
            });
        _messages.Setup(r => r.GetByIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, CancellationToken _) => _storedMessages.GetValueOrDefault(id));

        _users.Setup(u => u.GetUserAsync(It.IsAny<int>()))
            .ReturnsAsync((int id) => UserModel.Create("coordinator", $"user{id}", null, DateTimeOffset.UtcNow));

        _manager = new ChatSessionManager(NullLogger.Instance, _events, _chats.Object, _messages.Object,
            new Mock<IMediaUploadRepository>().Object, new Mock<IMediaStorage>().Object, _users.Object,
            _relations, "coordinator");
    }

    [Fact]
    public async Task RenameChannel_PersistsAndBroadcastsNewName()
    {
        var (_, chat) = await _manager.CreateAsync(new CreateSessionModel("General", new ChatSessionCreateData()), AuthorId);
        Assert.Null(await _manager.ChangeSettingsAsync(chat!.Id, "Announcements", "Updated description", AuthorId));
        Assert.Equal("Announcements", chat.Name);
        Assert.Equal("Updated description", chat.Description);
        _chats.Verify(r => r.UpdateAsync(chat, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal("Announcements", Assert.Single(_events.Of<ChatSessionReconfiguredEvent>()).Session.Name);
    }

    [Fact]
    public async Task RenameChannel_RejectsDuplicateAndMissingChat()
    {
        var (_, chat) = await _manager.CreateAsync(new CreateSessionModel("General", new ChatSessionCreateData()), AuthorId);
        await _manager.CreateAsync(new CreateSessionModel("Announcements", new ChatSessionCreateData()), AuthorId);
        Assert.Equal(ErrorCode.NameTaken, await _manager.ChangeSettingsAsync(chat!.Id, "Announcements", "Updated description", AuthorId));
        Assert.Equal("General", chat.Name);
        Assert.Null(chat.Description);
        Assert.Equal(ErrorCode.SessionNotFound, await _manager.ChangeSettingsAsync(999, "Missing", "Updated description", AuthorId));
        Assert.Empty(_events.Of<ChatSessionReconfiguredEvent>());
    }

    [Theory]
    [InlineData(ChatKind.Direct)]
    [InlineData(ChatKind.Group)]
    public async Task RenameChannel_DoesNotChangePrivateChats(ChatKind kind)
    {
        var (_, chat) = await _manager.CreateAsync(new CreateSessionModel("Private",
            new ChatSessionCreateData(Kind: kind, MemberIds: [2])), AuthorId);
        Assert.Equal(ErrorCode.InvalidValue, await _manager.ChangeSettingsAsync(chat!.Id, "Changed", "Updated description", AuthorId));
        Assert.Equal("Private", chat.Name);
    }

    [Fact]
    public async Task RenameChannel_FailedSaveRestoresNameAndDoesNotBroadcast()
    {
        var (_, chat) = await _manager.CreateAsync(new CreateSessionModel("General", new ChatSessionCreateData()), AuthorId);
        _chats.Setup(r => r.UpdateAsync(chat!, It.IsAny<CancellationToken>())).ThrowsAsync(new IOException("Save failed"));
        Assert.Equal(ErrorCode.Internal, await _manager.ChangeSettingsAsync(chat!.Id, "Changed", "Updated description", AuthorId));
        Assert.Equal("General", chat.Name);
        Assert.Null(chat.Description);
        Assert.Empty(_events.Of<ChatSessionReconfiguredEvent>());
    }

    [Fact]
    public async Task DirectChat_ConcurrentReverseCreation_ReturnsOneConversation()
    {
        var results = await Task.WhenAll(
            _manager.CreateAsync(new CreateSessionModel("Second",
                new ChatSessionCreateData(Kind: ChatKind.Direct, MemberIds: [2])), 1),
            _manager.CreateAsync(new CreateSessionModel("First",
                new ChatSessionCreateData(Kind: ChatKind.Direct, MemberIds: [1])), 2));
        Assert.All(results, result => Assert.Null(result.result));
        Assert.Same(results[0].session, results[1].session);
        Assert.True(results[0].session!.MemberIds.SetEquals([1, 2]));
        Assert.Single(_manager.GetAllSessions());
        Assert.False(results[0].session!.IsAdmin(1));
        Assert.Equal(ErrorCode.InsufficientPermissions, await _manager.DeleteAsync(results[0].session!.Id, 1));
    }

    [Fact]
    public async Task DirectChat_WithADeletedMember_TakesNoMessages()
    {
        _users.Setup(u => u.GetUserAsync(2)).ReturnsAsync((UserModel?)null);
        var (_, chat) = await _manager.CreateAsync(new CreateSessionModel("Direct",
            new ChatSessionCreateData(Kind: ChatKind.Direct, MemberIds: [2])), 1);
        var (error, message) = await _manager.AddMessageWithResultAsync(chat!.Id, new NewChatMessageModel
        {
            ChatId = chat.Id, TextContent = new ChatTextContentDTO { Text = "hi" }
        }, 1);
        Assert.Equal(ErrorCode.UserNotFound, error);
        Assert.Null(message);
    }

    private static NewChatMessageModel Text(int chatId, string text) =>
        new() { ChatId = chatId, TextContent = new ChatTextContentDTO { Text = text } };

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public async Task DirectChat_WithABlock_IsClosedToBoth_ButStays(int blocker, int blocked)
    {
        var create = new CreateSessionModel("Direct", new ChatSessionCreateData(Kind: ChatKind.Direct, MemberIds: [1, 2]));
        var (_, chat) = await _manager.CreateAsync(create, 1);
        _relations.Block(blocker, blocked);

        foreach (var userId in new[] { 1, 2 })
        {
            Assert.Equal(ErrorCode.InsufficientPermissions,
                (await _manager.AddMessageWithResultAsync(chat!.Id, Text(chat.Id, "hi"), userId)).result);
            Assert.Equal(ErrorCode.InsufficientPermissions, await _manager.EditMessageAsync(chat.Id, 1, "hi", userId));
            Assert.Equal(ErrorCode.InsufficientPermissions, await _manager.SetReactionAsync(chat.Id, 1, "👍", true, userId));
            // Opening the chat there is still works
            Assert.Same(chat, (await _manager.CreateAsync(create, userId)).session);
        }
    }

    [Fact]
    public async Task DirectChat_IsNotCreated_WhenEitherBlockedTheOther()
    {
        _relations.Block(2, 1);
        foreach (var userId in new[] { 1, 2 })
            Assert.Equal(ErrorCode.InsufficientPermissions, (await _manager.CreateAsync(new CreateSessionModel("Direct",
                new ChatSessionCreateData(Kind: ChatKind.Direct, MemberIds: [1, 2])), userId)).result);
        Assert.Empty(_manager.GetAllSessions());
    }

    [Fact]
    public async Task Group_IsNotForcedOnWhoBlockedItsOwner()
    {
        _relations.Block(3, 1);
        Assert.Equal(ErrorCode.InsufficientPermissions, (await _manager.CreateAsync(new CreateSessionModel("Friends",
            new ChatSessionCreateData(Kind: ChatKind.Group, MemberIds: [2, 3])), 1)).result);

        var (_, group) = await _manager.CreateAsync(new CreateSessionModel("Friends",
            new ChatSessionCreateData(Kind: ChatKind.Group, MemberIds: [2])), 1);
        Assert.Equal(ErrorCode.InsufficientPermissions,
            await _manager.ChangeGroupAsync(group!.Id, "Friends", [1, 2, 3], 1, 1, false));
        // A member who blocks the owner later stays, and the group can still be changed
        _relations.Block(2, 1);
        Assert.Null(await _manager.ChangeGroupAsync(group.Id, "Renamed", [1, 2], 1, 1, false));
    }

    [Fact]
    public async Task Group_OnlyOwnerChangesMembers_AndOnlyMemberMayLeave()
    {
        var (_, group) = await _manager.CreateAsync(new CreateSessionModel("Friends",
            new ChatSessionCreateData(Kind: ChatKind.Group, MemberIds: [2, 3])), 1);
        Assert.Equal(ErrorCode.InsufficientPermissions,
            await _manager.ChangeGroupAsync(group!.Id, "Hijacked", [2], 2, 2, false));
        Assert.Equal(ErrorCode.Conflict,
            await _manager.ChangeGroupAsync(group.Id, group.Name, [], 1, 1, true));
        Assert.Null(await _manager.ChangeGroupAsync(group.Id, "Renamed", [1, 2], 2, 1, false));
        Assert.Equal("Renamed", group.Name);
        Assert.Equal(2, group.OwnerUserId);
        Assert.False(group.MemberIds.Contains(3));
        Assert.Null(await _manager.ChangeGroupAsync(group.Id, group.Name, [], 2, 1, true));
        Assert.True(group.MemberIds.SetEquals([2]));
        Assert.Equal(ErrorCode.InsufficientPermissions,
            await _manager.ChangeGroupAsync(group.Id, group.Name, [], 2, 3, true));
    }

    [Fact]
    public async Task GroupAvatar_OnlyOwnerSetsIt_AndItSurvivesMembershipChanges()
    {
        var (_, group) = await _manager.CreateAsync(new CreateSessionModel("Friends",
            new ChatSessionCreateData(Kind: ChatKind.Group, MemberIds: [2, 3])), 1);
        var (_, channel) = await _manager.CreateAsync(new CreateSessionModel("General", new ChatSessionCreateData()), 1);
        Assert.Null(group!.AvatarUrl);

        Assert.Equal(ErrorCode.InsufficientPermissions, (await _manager.SetGroupAvatarAsync(group.Id, "/media/avatars/a", 2)).result);
        Assert.Equal(ErrorCode.ChatNotFound, (await _manager.SetGroupAvatarAsync(channel!.Id, "/media/avatars/a", 1)).result);
        Assert.Empty(_events.Of<ChatSessionReconfiguredEvent>());

        var (result, previous) = await _manager.SetGroupAvatarAsync(group.Id, "/media/avatars/a", 1);
        Assert.Null(result);
        Assert.Null(previous);
        Assert.Equal("/media/avatars/a", group.AvatarUrl);
        _chats.Verify(r => r.UpdateAsync(group, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal("/media/avatars/a", Assert.Single(_events.Of<ChatSessionReconfiguredEvent>()).Session.AvatarUrl);

        Assert.Null(await _manager.ChangeGroupAsync(group.Id, "Renamed", [1, 2], 1, 1, false));
        Assert.Equal("/media/avatars/a", group.AvatarUrl);
        _chats.Verify(r => r.UpdateWithSystemMessagesAsync(
            It.Is<Core.Models.TextChat.ChatSessionModel>(m => m.AvatarUrl == "/media/avatars/a"),
            It.IsAny<IReadOnlyList<ChatMessageModel>>(), It.IsAny<CancellationToken>()), Times.Once);

        (result, previous) = await _manager.SetGroupAvatarAsync(group.Id, null, 1);
        Assert.Null(result);
        Assert.Equal("/media/avatars/a", previous);
        Assert.Null(group.AvatarUrl);
    }

    [Fact]
    public async Task FailedGroupAvatarWrite_KeepsThePreviousPicture()
    {
        var (_, group) = await _manager.CreateAsync(new CreateSessionModel("Friends",
            new ChatSessionCreateData(Kind: ChatKind.Group, MemberIds: [2])), 1);
        _chats.Setup(r => r.UpdateAsync(It.IsAny<Core.Models.TextChat.ChatSessionModel>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException());
        Assert.Equal(ErrorCode.Internal, (await _manager.SetGroupAvatarAsync(group!.Id, "/media/avatars/a", 1)).result);
        Assert.Null(group.AvatarUrl);
        Assert.Empty(_events.Of<ChatSessionReconfiguredEvent>());
    }

    [Fact]
    public async Task MembershipChanges_StoreSystemMessages_AndRepeatingChangeDoesNotDuplicateThem()
    {
        var (_, group) = await _manager.CreateAsync(new CreateSessionModel("Friends",
            new ChatSessionCreateData(Kind: ChatKind.Group, MemberIds: [2, 3])), 1);
        Assert.Null(await _manager.ChangeGroupAsync(group!.Id, "Friends", [1, 3, 4], 1, 1, false));
        var notifications = _events.Of<ChatSessionMessageAddedEvent>().ToList();
        Assert.Equal(new[] { ChatSystemEventKind.MemberAdded, ChatSystemEventKind.MemberRemoved },
            notifications.Select(e => e.Message.SystemContent!.Kind));
        Assert.Equal(new int?[] { 4, 2 }, notifications.Select(e => e.Message.SystemContent!.SubjectUserId));
        Assert.All(notifications, e =>
        {
            Assert.True(e.Message.IsSystem);
            Assert.True(e.Message.IsReadOnly);
            Assert.Equal(UserModel.SystemUserId, e.Message.SenderUserId);
            Assert.Equal(1, e.Message.SystemContent!.ActorUserId);
            Assert.NotEmpty(e.Message.TextContent!.Text);
        });
        Assert.Same(notifications.Last().Message, group.LastMessage);
        Assert.Null(await _manager.ChangeGroupAsync(group.Id, "Friends", [1, 3, 4], 1, 1, false));
        Assert.Equal(2, _events.Of<ChatSessionMessageAddedEvent>().Count());
        Assert.Null(await _manager.ChangeGroupAsync(group.Id, "", [], 1, 3, true));
        Assert.Equal(ChatSystemEventKind.MemberLeft, _events.Of<ChatSessionMessageAddedEvent>().Last().Message.SystemContent!.Kind);
        foreach (var notification in notifications)
        {
            Assert.Equal(ErrorCode.InsufficientPermissions,
                await _manager.EditMessageAsync(group.Id, notification.Message.Id, "forged", 1));
            Assert.Equal(ErrorCode.InsufficientPermissions,
                await _manager.DeleteMessageAsync(group.Id, notification.Message.Id, 1, _ => Task.FromResult(true)));
            Assert.Equal(ErrorCode.InsufficientPermissions,
                await _manager.SetPinnedAsync(group.Id, notification.Message.Id, true, 1));
            Assert.Equal(ErrorCode.InsufficientPermissions,
                await _manager.SetReactionAsync(group.Id, notification.Message.Id, "👍", true, 1));
        }
    }

    [Fact]
    public async Task FailedMembershipWrite_DoesNotChangeAudienceOrPublishMessages()
    {
        var (_, group) = await _manager.CreateAsync(new CreateSessionModel("Friends",
            new ChatSessionCreateData(Kind: ChatKind.Group, MemberIds: [2])), 1);
        _chats.Setup(r => r.UpdateWithSystemMessagesAsync(It.IsAny<Core.Models.TextChat.ChatSessionModel>(),
            It.IsAny<IReadOnlyList<ChatMessageModel>>(), It.IsAny<CancellationToken>())).ThrowsAsync(new IOException());
        Assert.Equal(ErrorCode.Internal, await _manager.ChangeGroupAsync(group!.Id, "Changed", [1, 3], 1, 1, false));
        Assert.True(group.MemberIds.SetEquals([1, 2]));
        Assert.Equal("Friends", group.Name);
        Assert.Empty(_events.Of<ChatSessionMessageAddedEvent>());
        Assert.Empty(_events.Of<ChatSessionReconfiguredEvent>());
    }

    [Theory]
    [InlineData(ChatSystemEventKind.CallStarted)]
    [InlineData(ChatSystemEventKind.CallEnded)]
    public async Task CallEvents_UsePersistedChatMessageDelivery(ChatSystemEventKind kind)
    {
        var chatId = await CreateChat("calls");
        _messages.Setup(r => r.AddAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChatMessageModel message, CancellationToken _) => { message.Id = 20; return message; });
        var content = new ChatSystemContent { Kind = kind, ActorUserId = 1, CallId = Guid.NewGuid() };
        Assert.Null(await _manager.AddCallSystemMessageAsync(chatId, content));
        var message = Assert.Single(_events.Of<ChatSessionMessageAddedEvent>()).Message;
        Assert.Equal(content.ToModel(), message.SystemContent);
        Assert.True(message.IsSystem);
        Assert.Equal(20, message.Id);
        Assert.Equal(content, Server.Application.Mappers.ChatMessageMapperExtensions.ToDto(message).SystemContent);
        Assert.Equal(ErrorCode.InvalidValue, await _manager.AddCallSystemMessageAsync(chatId,
            content with { CallId = Guid.Empty }));
    }

    [Theory]
    [InlineData(ChatKind.Direct)]
    [InlineData(ChatKind.Group)]
    public async Task PrivateChats_RequireAnotherParticipant(ChatKind kind)
    {
        var (error, _) = await _manager.CreateAsync(new CreateSessionModel("Empty",
            new ChatSessionCreateData(Kind: kind, MemberIds: [1, 1])), 1);
        Assert.Equal(ErrorCode.InvalidValue, error);
        Assert.Empty(_manager.GetAllSessions());
    }

    [Fact]
    public async Task DeletingLastMessage_RestoresPreviousPreview()
    {
        var id = await CreateChat("preview");
        StoreMessage(1, id);
        StoreMessage(2, id);
        _manager.TryGetSession(id, out var chat);
        chat!.SetLastMessage(_storedMessages[2]);
        _messages.Setup(repository => repository.DeleteAsync(2, It.IsAny<CancellationToken>())).ReturnsAsync(3L);
        _messages.Setup(repository => repository.GetLastMessagesAsync(id, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { _storedMessages[1] });
        Assert.Null(await _manager.DeleteMessageAsync(id, 2, AuthorId));
        Assert.Equal(1, chat.LastMessage!.Id);
        Assert.Single(_events.Of<ChatSessionReconfiguredEvent>());
    }

    private static CreateSessionModel Chat(string name) => new(name, new ChatSessionCreateData());

    private async Task<int> CreateChat(string name)
    {
        var (result, chat) = await _manager.CreateAsync(Chat(name), AuthorId);
        Assert.Equal(null, result);
        return chat!.Id;
    }

    private void StoreMessage(int messageId, int chatId)
    {
        var message = ChatMessageModel.Create(chatId, AuthorId, DateTimeOffset.UtcNow, new ChatTextContentModel { Text = "hello" });
        message.Id = messageId;
        _storedMessages[messageId] = message;
    }

    [Theory]
    [InlineData("/roll 7-7", ChatCommandKind.Roll)]
    [InlineData("/flip", ChatCommandKind.Flip)]
    public async Task Command_StoresAndPublishesOneServerGeneratedOutcome(string text, ChatCommandKind kind)
    {
        int chatId = await CreateChat("commands");
        ChatMessageModel? stored = null;
        _messages.Setup(r => r.AddAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChatMessageModel message, CancellationToken _) =>
            {
                stored = message;
                message.Id = 5;
                _storedMessages[5] = message;
                return message;
            });
        var forged = new ChatCommandResult { Kind = ChatCommandKind.Roll, Minimum = 1, Maximum = 1000, Value = 999 };
        Assert.Null(await _manager.AddMessageAsync(chatId, new NewChatMessageModel
        {
            ChatId = chatId, TextContent = new ChatTextContentDTO { Text = text, CommandResult = forged }
        }, AuthorId));
        Assert.NotNull(stored);
        var outcome = stored.TextContent!.CommandResult!;
        Assert.True(outcome.IsValid());
        Assert.Equal(kind, outcome.Kind);
        Assert.NotEqual(forged, outcome.ToDto());
        if (kind == ChatCommandKind.Roll) Assert.Equal(7, outcome.Value);
        var notification = Assert.Single(_events.Of<ChatSessionMessageAddedEvent>());
        Assert.Same(stored, notification.Message);
        _messages.Verify(r => r.AddAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(ErrorCode.InsufficientPermissions, await _manager.EditMessageAsync(chatId, 5, "/roll 1-1000", AuthorId));
        Assert.Equal(outcome, stored.TextContent.CommandResult);
    }

    [Fact]
    public async Task RepeatedClientMessageId_AnswersWithTheStoredMessage_AndStoresNothing()
    {
        int chatId = await CreateChat("repeats");
        var clientMessageId = Guid.NewGuid();
        ChatMessageModel? stored = null;
        _messages.Setup(r => r.AddAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChatMessageModel message, CancellationToken _) =>
            {
                message.Id = 7;
                stored = message;
                return message;
            });
        _messages.Setup(r => r.GetByClientMessageIdAsync(chatId, AuthorId, clientMessageId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => stored);
        NewChatMessageModel Message() => new()
        {
            ChatId = chatId, TextContent = new ChatTextContentDTO { Text = "hi" }, ClientMessageId = clientMessageId
        };

        var (firstResult, first) = await _manager.AddMessageWithResultAsync(chatId, Message(), AuthorId);
        var (repeatResult, repeat) = await _manager.AddMessageWithResultAsync(chatId, Message(), AuthorId);

        Assert.Null(firstResult);
        Assert.Null(repeatResult);
        Assert.Equal(clientMessageId, first!.ClientMessageId);
        Assert.Same(first, repeat);
        _messages.Verify(r => r.AddAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Single(_events.Of<ChatSessionMessageAddedEvent>());
    }

    [Theory]
    [InlineData("/roll 100-1")]
    [InlineData("/roll 1-1001")]
    [InlineData("/flip heads")]
    public async Task InvalidCommand_DoesNotStoreOrPublishMessage(string text)
    {
        int chatId = await CreateChat("invalid-commands");
        Assert.Equal(ErrorCode.InvalidValue, await _manager.AddMessageAsync(chatId, new NewChatMessageModel
        {
            ChatId = chatId, TextContent = new ChatTextContentDTO { Text = text }
        }, AuthorId));
        _messages.Verify(r => r.AddAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Empty(_events.Of<ChatSessionMessageAddedEvent>());
    }

    [Fact]
    public async Task Pins_AreIdempotent_AndDoNotEditText()
    {
        var chatId = await CreateChat("pins");
        StoreMessage(5, chatId);
        _messages.Setup(r => r.CountPinnedAsync(chatId, It.IsAny<CancellationToken>())).ReturnsAsync(0);
        _messages.Setup(r => r.UpdateAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>())).ReturnsAsync(9);
        Assert.Null(await _manager.SetPinnedAsync(chatId, 5, true, 2));
        var pinnedAt = _storedMessages[5].PinnedAt;
        Assert.NotNull(pinnedAt);
        Assert.Equal(2, _storedMessages[5].PinnedByUserId);
        Assert.Null(await _manager.SetPinnedAsync(chatId, 5, true, 3));
        Assert.Equal(pinnedAt, _storedMessages[5].PinnedAt);
        Assert.Equal(2, _storedMessages[5].PinnedByUserId);
        Assert.Null(_storedMessages[5].EditTime);
        Assert.Null(await _manager.SetPinnedAsync(chatId, 5, false, 3));
        Assert.Null(_storedMessages[5].PinnedAt);
        Assert.Null(_storedMessages[5].PinnedByUserId);
        Assert.Equal(2, _events.Of<ChatSessionMessageEditedEvent>().Count());
        _messages.Verify(r => r.UpdateAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task PinLimitDoesNotPreventUnpinningOrIdempotentRequests()
    {
        var chat = await CreateChat("limit");
        StoreMessage(5, chat);
        _messages.Setup(r => r.CountPinnedAsync(chat, It.IsAny<CancellationToken>())).ReturnsAsync(100);
        Assert.Equal(ErrorCode.InvalidRequest, await _manager.SetPinnedAsync(chat, 5, true, 2));
        _storedMessages[5].SetPinned(true, 1, DateTimeOffset.UtcNow);
        Assert.Null(await _manager.SetPinnedAsync(chat, 5, true, 2));
        Assert.Null(await _manager.SetPinnedAsync(chat, 5, false, 2));
        Assert.False(_storedMessages[5].IsPinned);
        _messages.Verify(r => r.UpdateAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Pins_RejectCrossChatDeletedSystemAndArchivedMessages()
    {
        var chat = await CreateChat("pins");
        var other = await CreateChat("other");
        StoreMessage(5, other);
        Assert.Equal(ErrorCode.MessageNotFound, await _manager.SetPinnedAsync(chat, 5, true, 2));
        foreach (var system in new[] { true, false })
        {
            _storedMessages[5] = new ChatMessageModel
            {
                Id = 5, ChatId = chat, SenderUserId = 1, SentTime = DateTimeOffset.UtcNow,
                IsSystem = system, IsDeleted = !system
            };
            Assert.NotNull(await _manager.SetPinnedAsync(chat, 5, true, 2));
        }
        StoreMessage(5, chat);
        _manager.TryGetSession(chat, out var model);
        model!.Archive();
        Assert.Equal(ErrorCode.ChatReadOnly, await _manager.SetPinnedAsync(chat, 5, true, 2));
        _messages.Verify(r => r.UpdateAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Window_CentersOnTarget_AndContinuesDownToLiveEnd()
    {
        var chat = await CreateChat("window");
        foreach (var id in new[] { 1, 3, 5, 8, 10, 11 }) StoreMessage(id, chat);
        _messages.Setup(r => r.GetBeforeAsync(chat, It.IsAny<int?>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int _, int? before, int take, CancellationToken token) => _storedMessages.Values
                .Where(x => x.ChatId == chat && (!before.HasValue || x.Id < before))
                .OrderByDescending(x => x.Id).Take(take).OrderBy(x => x.Id).ToList());
        _messages.Setup(r => r.GetAfterAsync(chat, It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int _, int after, int take, CancellationToken token) => _storedMessages.Values
                .Where(x => x.ChatId == chat && x.Id > after).OrderBy(x => x.Id).Take(take).ToList());
        _messages.Setup(r => r.GetRevisionAsync(chat, It.IsAny<CancellationToken>())).ReturnsAsync(50);
        var around = await _manager.FetchWindowAsync(chat, 5,
            Shared.Models.Requests.SessionActions.ChatSession.ChatHistoryDirection.Around, 3);
        Assert.Null(around.result);
        Assert.Equal(new[] { 3, 5, 8 }, around.window!.Messages.Select(x => x.Id));
        Assert.True(around.window.HasOlder);
        Assert.True(around.window.HasNewer);
        Assert.Equal(50, around.window.Revision);
        var after = await _manager.FetchWindowAsync(chat, 8,
            Shared.Models.Requests.SessionActions.ChatSession.ChatHistoryDirection.After, 3);
        Assert.Equal(new[] { 10, 11 }, after.window!.Messages.Select(x => x.Id));
        Assert.True(after.window.HasOlder);
        Assert.False(after.window.HasNewer);
    }

    [Fact]
    public async Task Window_RejectsMissingCrossChatAndDeletedTargets()
    {
        var chat = await CreateChat("window");
        var other = await CreateChat("other");
        StoreMessage(5, other);
        var direction = Shared.Models.Requests.SessionActions.ChatSession.ChatHistoryDirection.Around;
        Assert.Equal(ErrorCode.MessageNotFound, (await _manager.FetchWindowAsync(chat, 5, direction, 30)).result);
        Assert.Equal(ErrorCode.MessageNotFound, (await _manager.FetchWindowAsync(chat, 6, direction, 30)).result);
        _storedMessages[5] = new ChatMessageModel
        { Id = 5, ChatId = chat, SenderUserId = 1, SentTime = DateTimeOffset.UtcNow, IsDeleted = true };
        Assert.Equal(ErrorCode.MessageNotFound, (await _manager.FetchWindowAsync(chat, 5, direction, 30)).result);
    }

    [Theory]
    [InlineData("👍")]
    [InlineData("🦊")]
    [InlineData("👍🏽")]
    [InlineData("👨‍👩‍👧‍👦")]
    [InlineData("🇷🇺")]
    public async Task Reactions_ArePerUserAndIdempotent_WithoutEditingTheText(string emoji)
    {
        var chatId = await CreateChat("general");
        StoreMessage(5, chatId);
        _messages.Setup(r => r.UpdateAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>())).ReturnsAsync(9);

        Assert.Null(await _manager.SetReactionAsync(chatId, 5, emoji, true, 2));
        Assert.Null(await _manager.SetReactionAsync(chatId, 5, emoji, true, 2));
        Assert.Null(await _manager.SetReactionAsync(chatId, 5, emoji, true, 3));
        Assert.Equal(2, _storedMessages[5].Reactions.Count);
        Assert.Null(await _manager.SetReactionAsync(chatId, 5, emoji, false, 2));
        Assert.Null(await _manager.SetReactionAsync(chatId, 5, emoji, false, 2));

        var reaction = Assert.Single(_storedMessages[5].Reactions);
        Assert.Equal(3, reaction.UserId);
        Assert.Equal(emoji, reaction.Emoji);
        Assert.Null(_storedMessages[5].EditTime);
        Assert.Equal("hello", _storedMessages[5].TextContent!.Text);
        Assert.Equal(3, _events.Of<ChatSessionMessageEditedEvent>().Count());
        Assert.All(_events.Of<ChatSessionMessageEditedEvent>(), e => Assert.Equal(9, e.Message.Revision));
        _messages.Verify(r => r.UpdateAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task Reactions_RejectUnknownChat_CrossChatMessage_AndInvalidEmoji()
    {
        var chatId = await CreateChat("general");
        var otherChat = await CreateChat("other");
        StoreMessage(5, otherChat);

        Assert.Equal(ErrorCode.ChatNotFound, await _manager.SetReactionAsync(999, 5, "👍", true, 2));
        Assert.Equal(ErrorCode.MessageNotFound, await _manager.SetReactionAsync(chatId, 5, "👍", true, 2));
        Assert.NotNull(await _manager.SetReactionAsync(otherChat, 5, "text", true, 2));
        _messages.Verify(r => r.UpdateAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task Reactions_RejectDeletedSystemAndReadOnlyMessages(bool deleted, bool system, bool readOnly)
    {
        var chatId = await CreateChat("general");
        _storedMessages[5] = new ChatMessageModel
        {
            Id = 5, ChatId = chatId, SenderUserId = AuthorId, SentTime = DateTimeOffset.UtcNow,
            IsDeleted = deleted, IsSystem = system, IsReadOnly = readOnly
        };
        Assert.NotNull(await _manager.SetReactionAsync(chatId, 5, "👍", true, 2));
        _messages.Verify(r => r.UpdateAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Reactions_RejectArchivedChats()
    {
        var chatId = await CreateChat("general");
        StoreMessage(5, chatId);
        Assert.True(_manager.TryGetSession(chatId, out var chat));
        chat.Archive();
        Assert.Equal(ErrorCode.ChatReadOnly, await _manager.SetReactionAsync(chatId, 5, "👍", true, 2));
        _messages.Verify(r => r.UpdateAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    public static TheoryData<string> Changes => ["pin", "react", "edit"];

    private Task<ErrorCode?> ChangeAsync(string change, int chatId, int userId) => change switch
    {
        "pin" => _manager.SetPinnedAsync(chatId, 5, true, userId),
        "react" => _manager.SetReactionAsync(chatId, 5, "👍", true, userId),
        _ => _manager.EditMessageAsync(chatId, 5, "changed", userId)
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task EveryChangeOfAMessage_IsRefusedInAChatThatTakesNoMessages(string change)
    {
        var archived = await CreateChat("archived");
        var readOnly = await CreateChat("read-only");
        Assert.True(_manager.TryGetSession(archived, out var chat));
        chat.Archive();
        Assert.True(_manager.TryGetSession(readOnly, out chat));
        chat.Configure(new Core.Models.TextChat.ChatSessionOptions(IsReadOnly: true));

        StoreMessage(5, archived);
        Assert.Equal(ErrorCode.ChatReadOnly, await ChangeAsync(change, archived, AuthorId));
        StoreMessage(5, readOnly);
        Assert.Equal(ErrorCode.ChatReadOnly, await ChangeAsync(change, readOnly, AuthorId));
        _messages.Verify(r => r.UpdateAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task EveryChangeOfAMessage_IsRefusedToThoseOutsideAPrivateChat(string change)
    {
        var (_, group) = await _manager.CreateAsync(new CreateSessionModel("Friends",
            new ChatSessionCreateData(Kind: ChatKind.Group, MemberIds: [2, 3])), 2);
        // The author has left the group since
        StoreMessage(5, group!.Id);

        Assert.Equal(ErrorCode.InsufficientPermissions, await ChangeAsync(change, group.Id, AuthorId));
        _messages.Verify(r => r.UpdateAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task EveryChangeOfADeletedMessage_FindsNoMessage(string change)
    {
        var chatId = await CreateChat("general");
        _storedMessages[5] = new ChatMessageModel
        {
            Id = 5, ChatId = chatId, SenderUserId = AuthorId, SentTime = DateTimeOffset.UtcNow, IsDeleted = true
        };

        Assert.Equal(ErrorCode.MessageNotFound, await ChangeAsync(change, chatId, AuthorId));
    }

    [Fact]
    public async Task Create_RegistersTheChatAndAnnouncesIt()
    {
        var chatId = await CreateChat("general");

        Assert.True(_manager.TryGetSession(chatId, out var chat));
        Assert.Equal("general", chat.Name);
        Assert.Single(_events.Of<ChatSessionCreatedEvent>());
    }

    [Fact]
    public async Task Create_SameNameTwiceAtOnce_OnlyOneSucceeds()
    {
        var results = await Task.WhenAll(
            _manager.CreateAsync(Chat("general"), AuthorId),
            _manager.CreateAsync(Chat("general"), AuthorId));

        Assert.Single(results, r => r.result == null);
        Assert.Single(results, r => r.result == ErrorCode.NameTaken);
        Assert.Single(_manager.GetAllSessions());
    }

    [Fact]
    public async Task Delete_RemovesTheChat()
    {
        var chatId = await CreateChat("general");

        Assert.Equal(null, await _manager.DeleteAsync(chatId, AuthorId));

        Assert.False(_manager.TryGetSession(chatId, out _));
        _chats.Verify(r => r.RemoveAsync(chatId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Delete_UnknownChat_ReturnsSessionNotExists()
    {
        Assert.Equal(ErrorCode.SessionNotFound, await _manager.DeleteAsync(42, AuthorId));
    }

    [Fact]
    public async Task FetchMessage_OfAnotherChat_IsNotFound()
    {
        var chatId = await CreateChat("general");
        var otherChatId = await CreateChat("random");
        StoreMessage(messageId: 5, chatId: otherChatId);

        var (result, message) = await _manager.FetchMessageAsync(chatId, 5);

        Assert.Equal(ErrorCode.MessageNotFound, result);
        Assert.Null(message);
    }

    [Fact]
    public async Task FetchMessage_OfAChatOfAnotherCoordinator_IsNotFound()
    {
        StoreMessage(messageId: 5, chatId: 42);

        var (result, message) = await _manager.FetchMessageAsync(42, 5);

        Assert.Equal(ErrorCode.MessageNotFound, result);
        Assert.Null(message);
    }

    [Fact]
    public async Task FetchMessage_OfTheSameChat_IsFound()
    {
        var chatId = await CreateChat("general");
        StoreMessage(messageId: 5, chatId: chatId);

        var (result, message) = await _manager.FetchMessageAsync(chatId, 5);

        Assert.Equal(null, result);
        Assert.Equal(5, message!.Id);
    }

    [Fact]
    public async Task DeleteMessage_OfAnotherChat_IsNotDeleted()
    {
        var chatId = await CreateChat("general");
        var otherChatId = await CreateChat("random");
        StoreMessage(messageId: 5, chatId: otherChatId);

        var result = await _manager.DeleteMessageAsync(chatId, 5, AuthorId);

        Assert.Equal(ErrorCode.MessageNotFound, result);
        _messages.Verify(r => r.DeleteAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task EditMessage_OfAnotherChat_IsNotEdited()
    {
        var chatId = await CreateChat("general");
        var otherChatId = await CreateChat("random");
        StoreMessage(messageId: 5, chatId: otherChatId);

        var result = await _manager.EditMessageAsync(chatId, 5, "changed", AuthorId);

        Assert.Equal(ErrorCode.MessageNotFound, result);
        _messages.Verify(r => r.UpdateAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeleteMessage_AnnouncesTheRevisionOfTheDeletion()
    {
        var chatId = await CreateChat("general");
        StoreMessage(messageId: 5, chatId: chatId);
        _messages.Setup(r => r.DeleteAsync(5, It.IsAny<CancellationToken>())).ReturnsAsync(7);

        Assert.Equal(null, await _manager.DeleteMessageAsync(chatId, 5, AuthorId));

        var deleted = Assert.Single(_events.Of<ChatSessionMessageDeletedEvent>());
        Assert.Equal((5, 7L), (deleted.MessageId, deleted.Revision));
    }

    [Fact]
    public async Task DeleteMessage_AlreadyDeleted_IsNotAnnouncedAgain()
    {
        var chatId = await CreateChat("general");
        StoreMessage(messageId: 5, chatId: chatId);
        _messages.Setup(r => r.DeleteAsync(5, It.IsAny<CancellationToken>())).ReturnsAsync((long?)null);

        Assert.Equal(ErrorCode.MessageNotFound, await _manager.DeleteMessageAsync(chatId, 5, AuthorId));
        Assert.Empty(_events.Of<ChatSessionMessageDeletedEvent>());
    }

    [Fact]
    public async Task EditMessage_AnnouncesTheNewRevision()
    {
        var chatId = await CreateChat("general");
        StoreMessage(messageId: 5, chatId: chatId);
        _messages.Setup(r => r.UpdateAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>())).ReturnsAsync(9);

        Assert.Equal(null, await _manager.EditMessageAsync(chatId, 5, "changed", AuthorId));

        Assert.Equal(9, Assert.Single(_events.Of<ChatSessionMessageEditedEvent>()).Message.Revision);
    }

    [Fact]
    public async Task LinkPreview_IsPutIntoTheMessageAsAChange()
    {
        var chatId = await CreateChat("general");
        var message = ChatMessageModel.Create(chatId, AuthorId, DateTimeOffset.UtcNow,
            new ChatTextContentModel { Text = "https://example.com/a" });
        message.Id = 5;
        _storedMessages[5] = message;
        _messages.Setup(r => r.UpdateAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>())).ReturnsAsync(11);
        var preview = new ChatLinkPreviewModel
        {
            Id = 3, CoordinatorInstanceId = "coordinator", Url = "https://example.com/a", Title = "T", FetchedAt = DateTimeOffset.UtcNow
        };

        await _manager.SetLinkPreviewAsync(chatId, 5, preview);

        var edited = Assert.Single(_events.Of<ChatSessionMessageEditedEvent>()).Message;
        Assert.Equal((3, 11L), (edited.LinkPreview?.Id, edited.Revision));
        // A preview is not an edit of the author
        Assert.False(edited.IsEdited);
    }

    [Fact]
    public async Task LinkPreview_OfAnAddressTheMessageNoLongerHas_IsDropped()
    {
        var chatId = await CreateChat("general");
        StoreMessage(messageId: 5, chatId: chatId);

        await _manager.SetLinkPreviewAsync(chatId, 5, new ChatLinkPreviewModel
        {
            Id = 3, CoordinatorInstanceId = "coordinator", Url = "https://example.com/a", FetchedAt = DateTimeOffset.UtcNow
        });

        Assert.Empty(_events.Of<ChatSessionMessageEditedEvent>());
        _messages.Verify(r => r.UpdateAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task EditMessage_TurnsThePreviewOff()
    {
        var chatId = await CreateChat("general");
        StoreMessage(messageId: 5, chatId: chatId);
        _messages.Setup(r => r.UpdateAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>())).ReturnsAsync(9);

        Assert.Null(await _manager.EditMessageAsync(chatId, 5, "https://example.com", AuthorId, isLinkPreviewDisabled: true));

        Assert.True(Assert.Single(_events.Of<ChatSessionMessageEditedEvent>()).Message.IsLinkPreviewDisabled);
    }

    [Fact]
    public async Task FetchMessagesBefore_ReturnsThePageWithTheChatRevision()
    {
        var chatId = await CreateChat("general");
        _messages.Setup(r => r.GetRevisionAsync(chatId, It.IsAny<CancellationToken>())).ReturnsAsync(12);
        _messages.Setup(r => r.GetBeforeAsync(chatId, 40, 30, It.IsAny<CancellationToken>())).ReturnsAsync([]);

        var (result, page) = await _manager.FetchMessagesBeforeAsync(chatId, 40, 30);

        Assert.Equal(null, result);
        Assert.Equal(12, page!.Revision);
    }

    [Fact]
    public async Task FetchMessagesBefore_UnknownChat_ReturnsChatNotExists()
    {
        var (result, page) = await _manager.FetchMessagesBeforeAsync(42, null, 30);

        Assert.Equal(ErrorCode.ChatNotFound, result);
        Assert.Null(page);
    }
}
