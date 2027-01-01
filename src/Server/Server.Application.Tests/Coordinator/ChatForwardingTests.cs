using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Server.Application.Abstractions.Media;
using Server.Application.Abstractions.Persistence;
using Server.Application.Coordinator.Events;
using Server.Application.Coordinator.Handlers.Chat;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Roles;
using Server.Application.Coordinator.Sessions.Chat;
using Server.Application.Coordinator.Users;
using Server.Application.Tests.Fakes;
using Server.Core.Models;
using Server.Core.Models.Coordinator.Settings;
using Server.Core.Models.Media;
using Server.Core.Models.TextChat;
using Server.Core.Models.TextChat.Messages;
using Server.Core.Models.TextChat.Messages.Content;
using Server.Core.Models.User;
using Shared.Enums;
using Shared.Models.Requests.SessionActions.ChatSession;

namespace Server.Application.Tests.Coordinator;

/// <summary>A message put into another chat, from the request to what is stored.</summary>
public sealed class ChatForwardingTests
{
    private const string Coordinator = "coordinator";
    private const int AuthorId = 1;
    private const int UserId = 2;
    private const int PeerId = 3;
    private const int StrangerId = 4;
    private const int ChannelId = 10;
    private const int DirectId = 11;
    private const int PrivateId = 12;
    private const int NoFilesId = 13;
    private const int SourceId = 50;

    private readonly Mock<IChatSessionRepository> _chats = new();
    private readonly Mock<IMessagesRepository> _messages = new();
    private readonly Mock<IMediaUploadRepository> _uploads = new();
    private readonly Mock<IMediaStorage> _storage = new();
    private readonly Mock<IUserManager> _users = new();
    private readonly Mock<ICoordinatorPermissions> _permissions = new();
    private readonly RecordingEventBus _events = new();
    private readonly TestRelations _relations = new();
    private readonly Dictionary<string, MediaUploadModel> _rows = new();
    private readonly HashSet<string> _files = [];
    private readonly List<ChatMessageModel> _stored = [];
    private readonly HashSet<(int User, int Chat, Permission Permission)> _refused = [];
    private readonly ChatSessionManager _manager;
    private CoordinatorMediaSettings _media = new(1000, 1000);

    public ChatForwardingTests()
    {
        _chats.Setup(r => r.GetByCoordinatorIdAsync(Coordinator, It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            Chat(ChannelId, ChatKind.ServerChannel),
            Chat(DirectId, ChatKind.Direct, UserId, PeerId),
            Chat(PrivateId, ChatKind.Group, AuthorId, PeerId),
            Chat(NoFilesId, ChatKind.ServerChannel, attachments: false)
        ]);
        _users.Setup(u => u.GetUserAsync(It.IsAny<int>()))
            .ReturnsAsync((int id) => UserModel.Create(Coordinator, $"user{id}", null, DateTimeOffset.UtcNow));

        _messages.Setup(r => r.GetByIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, CancellationToken _) => _stored.Find(message => message.Id == id));
        _messages.Setup(r => r.GetByClientMessageIdAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int chat, int sender, Guid id, CancellationToken _) =>
                _stored.Find(m => m.ChatId == chat && m.SenderUserId == sender && m.ClientMessageId == id));
        _messages.Setup(r => r.AddAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChatMessageModel message, CancellationToken _) => Store(message, 100 + _stored.Count));

        _uploads.Setup(r => r.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string id, CancellationToken _) => _rows.GetValueOrDefault(id));
        _uploads.Setup(r => r.AddAsync(It.IsAny<MediaUploadModel>(), It.IsAny<CancellationToken>()))
            .Callback((MediaUploadModel upload, CancellationToken _) => _rows.Add(upload.Id, upload)).Returns(Task.CompletedTask);
        _uploads.Setup(r => r.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((string id, CancellationToken _) => _rows.Remove(id)).Returns(Task.CompletedTask);
        _uploads.Setup(r => r.GetTotalSizeAsync(Coordinator, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _rows.Values.Sum(row => row.Size));
        _storage.Setup(s => s.CopyAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string id, string copyId, CancellationToken _) => _files.Contains(id) && _files.Add(copyId));
        _storage.Setup(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((string id, CancellationToken _) => _files.Remove(id)).Returns(Task.CompletedTask);

        _permissions.Setup(p => p.HasIn(It.IsAny<int>(), It.IsAny<SessionModel>(), It.IsAny<Permission>()))
            .Returns((int user, SessionModel chat, Permission permission) => !_refused.Contains((user, chat.Id, permission)));

        _manager = new ChatSessionManager(NullLogger.Instance, _events, _chats.Object, _messages.Object, _uploads.Object,
            _storage.Object, _users.Object, _relations, Coordinator, () => _media);
        _manager.LoadAsync().GetAwaiter().GetResult();
    }

    private static ChatSessionModel Chat(int id, ChatKind kind, int first = 0, int second = 0, bool attachments = true)
    {
        var chat = new ChatSessionModel(id, Coordinator, $"chat{id}", AuthorId, AuthorId,
            new ChatSessionOptions(IsAttachmentsAllowed: attachments));
        if (kind != ChatKind.ServerChannel)
            chat.SetAudience(kind, [first, second]);
        return chat;
    }

    private ChatMessageModel Store(ChatMessageModel message, int id)
    {
        foreach (var upload in message.Images.SelectMany(image => new[] { image.UploadId, image.PreviewUploadId })
                     .Concat(message.Files.Select(file => file.UploadId)))
            _rows[upload] = _rows[upload] with { State = MediaUploadState.Attached, MessageId = id };
        message.Id = id;
        message.MarkChanged(1);
        _stored.Add(message);
        return message;
    }

    private string Upload(string id, MediaUploadKind kind, long size)
    {
        _rows[id] = new MediaUploadModel(id, Coordinator, AuthorId, ChannelId, kind, "image/png", size,
            MediaUploadState.Completed, DateTimeOffset.UtcNow);
        _files.Add(id);
        return id;
    }

    private ChatMessageModel Source(int chatId = ChannelId, string? text = "hi <@3>", bool withFiles = false) =>
        Store(ChatMessageModel.Create(chatId, AuthorId, DateTimeOffset.UtcNow,
            text == null ? null : new ChatTextContentModel { Text = text },
            withFiles
                ?
                [
                    new ChatImageContentModel
                    {
                        Id = 5, FileName = "cat.png", Size = 100, MimeType = "image/png", Width = 4, Height = 3,
                        UploadId = Upload("image", MediaUploadKind.Image, 100),
                        PreviewUploadId = Upload("preview", MediaUploadKind.ImagePreview, 10)
                    }
                ]
                : null,
            files: withFiles
                ? [new ChatFileContentModel { Id = 6, FileName = "a.zip", Size = 50, MimeType = "application/zip", UploadId = Upload("file", MediaUploadKind.File, 50) }]
                : null), SourceId);

    private async Task<ErrorCode?> Send(int chatId, int sourceChatId = ChannelId, Guid? clientMessageId = null)
    {
        Shared.Models.BaseMessage? answer = null;
        var sender = new Mock<IMessageSender>();
        sender.Setup(s => s.SendMessageById(It.IsAny<string>(), It.IsAny<Shared.Models.BaseMessage>()))
            .Callback((string _, Shared.Models.BaseMessage message) => answer = message);
        await new ForwardMessageHandler(_manager, _permissions.Object, sender.Object).HandleMessage(
            new ForwardMessageRequest(chatId, sourceChatId, SourceId) { SenderId = UserId, ClientMessageId = clientMessageId },
            "connection");
        return answer is Shared.Models.Responses.ErrorResponse error ? error.Code : null;
    }

    private ChatMessageModel Copy => Assert.Single(_stored, message => message.Id != SourceId);

    [Fact]
    public async Task ACopy_KeepsTheTextAndTheAuthor_AndIsToldToTheChat()
    {
        Source();

        Assert.Null(await Send(DirectId));

        Assert.Equal((DirectId, UserId, AuthorId, "hi <@3>"),
            (Copy.ChatId, Copy.SenderUserId, Copy.ForwardedFromUserId, Copy.TextContent!.Text));
        Assert.Same(Copy, Assert.Single(_events.Of<ChatSessionMessageAddedEvent>()).Message);
    }

    [Fact]
    public async Task TheFiles_AreCopiedForTheNewMessage()
    {
        Source(withFiles: true);

        Assert.Null(await Send(DirectId));

        var image = Assert.Single(Copy.Images);
        var file = Assert.Single(Copy.Files);
        Assert.Equal(("cat.png", "a.zip"), (image.FileName, file.FileName));
        string[] copies = [image.UploadId, image.PreviewUploadId, file.UploadId];
        Assert.Empty(copies.Intersect(["image", "preview", "file"]));
        Assert.All(copies, id =>
        {
            Assert.Contains(id, _files);
            Assert.Equal((UserId, DirectId, MediaUploadState.Attached), (_rows[id].OwnerUserId, _rows[id].ChatId, _rows[id].State));
        });
        Assert.Equal(6, _files.Count);
    }

    [Fact]
    public async Task ARepeat_StoresNothing()
    {
        Source(withFiles: true);
        var id = Guid.NewGuid();

        Assert.Null(await Send(DirectId, clientMessageId: id));
        Assert.Null(await Send(DirectId, clientMessageId: id));

        Assert.Equal(6, _files.Count);
        Assert.Single(_events.Of<ChatSessionMessageAddedEvent>());
        Assert.Equal(id, Copy.ClientMessageId);
    }

    [Fact]
    public async Task WithoutRoom_NothingIsCopied()
    {
        Source(withFiles: true);
        _media = new CoordinatorMediaSettings(1000, 300);

        Assert.Equal(ErrorCode.StorageFull, await Send(DirectId));
        Assert.Equal(3, _files.Count);
    }

    [Fact]
    public async Task AMissingFile_TakesTheOtherCopiesBack()
    {
        Source(withFiles: true);
        _files.Remove("file");

        Assert.Equal(ErrorCode.AttachmentInvalid, await Send(DirectId));
        Assert.Equal(["image", "preview"], _files.Order());
        Assert.Equal(3, _rows.Count);
    }

    [Fact]
    public async Task AMessageThatIsNotStored_LeavesNoCopies()
    {
        Source(withFiles: true);
        _messages.Setup(r => r.AddAsync(It.IsAny<ChatMessageModel>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The database is gone."));

        Assert.NotNull(await Send(DirectId));
        Assert.Equal(3, _files.Count);
        Assert.Equal(3, _rows.Count);
    }

    [Fact]
    public async Task AStoredMessage_KeepsItsFiles_WhenTellingAboutItFails()
    {
        Source(withFiles: true);
        _events.BeforePublish = _ => throw new InvalidOperationException("Nobody hears.");

        await Send(DirectId);

        Assert.Equal(6, _files.Count);
        Assert.Contains(Copy.Files.Single().UploadId, _files);
    }

    [Fact]
    public async Task AMessageTheUserDoesNotSee_IsAnsweredAsMissing()
    {
        Source(PrivateId);
        Assert.Equal(ErrorCode.MessageNotFound, await Send(DirectId, PrivateId));
        // Nor through a chat they do see
        Assert.Equal(ErrorCode.MessageNotFound, await Send(DirectId));
        Assert.Equal(ErrorCode.MessageNotFound, await Send(DirectId, 999));

        _stored.Clear();
        Source();
        _refused.Add((UserId, ChannelId, Permission.ViewSessions));
        Assert.Equal(ErrorCode.MessageNotFound, await Send(DirectId));
        Assert.Single(_stored);
    }

    [Fact]
    public async Task AChatTheUserIsNotIn_TakesNothing()
    {
        Source(withFiles: true);
        Assert.Equal(ErrorCode.InsufficientPermissions, await Send(PrivateId));
        Assert.Equal(3, _files.Count);
    }

    [Theory]
    [InlineData(UserId, PeerId)]
    [InlineData(PeerId, UserId)]
    public async Task ABlockedDirectChat_TakesNothing(int owner, int target)
    {
        Source();
        _relations.Block(owner, target);
        Assert.Equal(ErrorCode.InsufficientPermissions, await Send(DirectId));
    }

    [Fact]
    public async Task Files_NeedTheRightToAttach_AndAChatThatTakesThem()
    {
        _refused.Add((UserId, DirectId, Permission.AttachFiles));
        Source(withFiles: true);
        Assert.Equal(ErrorCode.InsufficientPermissions, await Send(DirectId));
        Assert.Equal(ErrorCode.AttachmentsNotAllowed, await Send(NoFilesId));

        _stored.Clear();
        Source();
        Assert.Null(await Send(DirectId));
    }

    [Fact]
    public async Task ASystemMessage_IsNotForwarded()
    {
        var message = ChatMessageModel.CreateSystem(ChannelId, new ChatSystemContentModel
        {
            Kind = Shared.Models.DataTransferObjects.ChatSession.Messages.ChatSystemEventKind.MemberLeft,
            ActorUserId = StrangerId, SubjectUserId = StrangerId
        }, DateTimeOffset.UtcNow);
        Store(message, SourceId);

        Assert.Equal(ErrorCode.InsufficientPermissions, await Send(DirectId));
    }
}
