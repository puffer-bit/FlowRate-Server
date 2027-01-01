using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Server.Application.Abstractions.Media;
using Server.Application.Coordinator.Events;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Moderation;
using Server.Application.Coordinator.Roles;
using Server.Application.Coordinator.Sessions.Chat;
using Server.Application.Coordinator.Users;
using Server.Core.Models;
using Server.Core.Models.Coordinator.Settings;
using Server.Core.Models.Media;
using Server.Core.Models.TextChat;
using Server.Core.Models.TextChat.Messages;
using Server.Core.Models.TextChat.Messages.Content;
using Server.Core.Models.User;
using Server.Infrastructure.Database.Repositories;
using Server.Infrastructure.Tests.Database;
using Shared.Enums;
using Shared.Enums.User;
using Shared.Models;
using Shared.Models.DataTransferObjects;
using Shared.Models.Media;
using Shared.Models.Notifications.CoordinatorInfo;
using Shared.Validation;
using Xunit;

namespace Server.Infrastructure.Tests.Coordinator;

/// <summary>The reports with the tables of the database under them.</summary>
[Trait("Category", "DatabaseProvider")]
public sealed class ReportServiceTests : IDisposable
{
    private const string Coordinator = "coordinator";
    private const int Alice = 1, Bob = 2, Carol = 3;
    // Moderators, the second above the first
    private const int Mod = 10, Chief = 11;
    private const int Channel = 21, Direct = 22;
    private const int ChannelMessage = 31, DirectMessage = 32;

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly RepositoryTestDatabase _database = new();
    private readonly ReportRepository _repository;
    private readonly MediaUploadRepository _uploads;
    private readonly Mock<IMediaStorage> _storage = new();
    private readonly Mock<IChatSessionManager> _chats = new();
    private readonly Mock<IUserManager> _users = new();
    private readonly Mock<ICoordinatorPermissions> _permissions = new();
    private readonly Mock<IMessageSender> _sender = new();
    private readonly Clock _clock = new();
    private readonly List<(int[] To, ReportDTO Report)> _told = [];
    private readonly ReportService _reports;

    public ReportServiceTests()
    {
        using (var context = _database.CreateDbContext())
            context.Database.Migrate();
        _repository = new ReportRepository(_database);
        _uploads = new MediaUploadRepository(_database);

        var users = new[] { Alice, Bob, Carol, Mod, Chief }.ToDictionary(id => id, id => new UserModel(id, Coordinator,
            $"user{id}", UserState.Normal, UserStatus.Online, _clock.Now, _clock.Now));
        _users.Setup(u => u.GetUserAsync(It.IsAny<int>())).ReturnsAsync((int id) => users.GetValueOrDefault(id));
        _users.Setup(u => u.GetAllUsersAsync()).ReturnsAsync(users);
        _users.Setup(u => u.GetAllConnectedUsers()).Returns(users);
        _permissions.Setup(p => p.Has(It.IsAny<int>(), Permission.ManageReports)).Returns((int id, Permission _) => id >= Mod);
        _permissions.Setup(p => p.HasIn(It.IsAny<int>(), It.IsAny<SessionModel>(), Permission.ViewSessions)).Returns(true);
        _permissions.Setup(p => p.HighestPositionOfAsync(It.IsAny<int>())).ReturnsAsync((int id) => id >= Mod ? id : 0);

        AddChat(new ChatSessionModel(Channel, Coordinator, "general", Alice, 0, new ChatSessionOptions()));
        var direct = new ChatSessionModel(Direct, Coordinator, "direct", Alice, 0, new ChatSessionOptions());
        direct.SetAudience(ChatKind.Direct, [Alice, Bob]);
        AddChat(direct);
        AddMessage(Channel, ChannelMessage, Bob, "spam");
        AddMessage(Direct, DirectMessage, Bob, "threat");

        _storage.Setup(s => s.CopyAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _storage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => new MemoryStream([1]));
        _sender.Setup(s => s.BroadcastMessage(It.IsAny<IEnumerable<int>>(), It.IsAny<BaseMessage>()))
            .Callback((IEnumerable<int> to, BaseMessage message) =>
                _told.Add((to.ToArray(), ((CoordinatorReportChangedNotification)message).Report)));
        _reports = new ReportService(NullLogger.Instance, _repository, _uploads, _storage.Object, _chats.Object,
            _users.Object, _permissions.Object, _sender.Object, () => CoordinatorMediaSettings.Default, Coordinator, _clock);
    }

    public void Dispose() => _database.Dispose();

    private void AddChat(ChatSessionModel chat)
    {
        ChatSessionModel? found = chat;
        _chats.Setup(c => c.TryGetSession(chat.Id, out found)).Returns(true);
    }

    private void AddMessage(int chatId, int id, int authorId, string text, string? previewId = null) =>
        _chats.Setup(c => c.FetchMessageAsync(chatId, id)).ReturnsAsync((null, new ChatMessageModel
        {
            Id = id, ChatId = chatId, SenderUserId = authorId, SentTime = _clock.Now,
            TextContent = new ChatTextContentModel { Text = text },
            Images = previewId == null ? [] :
            [
                new ChatImageContentModel
                {
                    Id = 1, FileName = "cat.png", Size = 500, MimeType = "image/png", Width = 10, Height = 10,
                    UploadId = "original", PreviewUploadId = previewId
                }
            ]
        }));

    private Task<ErrorCode?> Report(int userId, int chatId = Channel, int messageId = ChannelMessage,
        ReportReason reason = ReportReason.Spam, string? comment = null) =>
        _reports.ReportMessageAsync(userId, chatId, messageId, reason, comment);

    [Fact]
    public async Task ReportsAboutOneMessage_AreOneReport_WithAComplaintOfEachUser()
    {
        Assert.Null(await Report(Alice));
        _clock.Now += TimeSpan.FromMinutes(1);
        Assert.Null(await Report(Carol, comment: "  again  "));
        Assert.Null(await Report(Alice, reason: ReportReason.Abuse));
        Assert.Null(await _reports.ReportUserAsync(Alice, Bob, ReportReason.Spam, null));

        var all = await _reports.ListAsync(Mod);
        Assert.Equal(2, all.Count);
        Assert.Null(all[0].Message);
        var report = all[1];
        Assert.Equal((Bob, "user2", "spam", "general"),
            (report.TargetUserId, report.Target!.Username, report.Message!.Text, report.Message.ChatName));
        Assert.Equal([(Alice, ReportReason.Abuse, null), (Carol, ReportReason.Spam, "again")],
            report.Complaints.Select(c => (c.UserId, c.Reason, c.Comment)).OrderBy(c => c.UserId));
        Assert.All(_told, told => Assert.Equal([Mod, Chief], told.To.Order()));
    }

    [Fact]
    public async Task WhatCannotBeReported_IsRefused()
    {
        Assert.Equal(ErrorCode.CannotTargetSelf, await Report(Bob));
        Assert.Equal(ErrorCode.CannotTargetSelf, await _reports.ReportUserAsync(Bob, Bob, ReportReason.Spam, null));
        Assert.Equal(ErrorCode.UserNotFound, await _reports.ReportUserAsync(Bob, 99, ReportReason.Spam, null));
        Assert.Equal(ErrorCode.MessageNotFound, await Report(Alice, chatId: 99));
        // Not a member of the direct chat
        Assert.Equal(ErrorCode.MessageNotFound, await Report(Carol, Direct, DirectMessage));
        Assert.Equal(ErrorCode.InvalidValue, await Report(Alice, reason: ReportReason.Other, comment: " "));
        Assert.Empty(await _reports.ListAsync(Mod));
    }

    [Fact]
    public async Task AReportAboutAModerator_DoesNotExistForThem()
    {
        Assert.Null(await _reports.ReportUserAsync(Alice, Mod, ReportReason.Abuse, null));
        Assert.Equal([Chief], Assert.Single(_told).To);
        Assert.Empty(await _reports.ListAsync(Mod));
        var id = Assert.Single(await _reports.ListAsync(Chief)).Id;
        Assert.Equal(ErrorCode.ReportNotFound, (await _reports.SetClosedAsync(Mod, id, true)).Error);
        Assert.Equal(ErrorCode.ReportNotFound, (await _reports.DeleteMessageAsync(Mod, id)).Error);
    }

    [Fact]
    public async Task AClosedReport_StaysClosed_AndTheNextComplaintIsANewOne()
    {
        await Report(Alice);
        var id = (await _reports.ListAsync(Mod)).Single().Id;
        var (error, closed) = await _reports.SetClosedAsync(Mod, id, true);
        Assert.Null(error);
        Assert.Equal(("user10", _clock.Now), (closed!.ClosedBy!.Username, closed.ClosedAt));

        await Report(Alice);
        var all = await _reports.ListAsync(Mod);
        Assert.Equal([false, true], all.Select(r => r.ClosedAt != null));
        Assert.Equal(ErrorCode.Conflict, (await _reports.SetClosedAsync(Mod, id, false)).Error);

        await _reports.SetClosedAsync(Mod, all[0].Id, true);
        var opened = (await _reports.SetClosedAsync(Mod, id, false)).Report!;
        Assert.Equal((null, null), (opened.ClosedAt, opened.ClosedBy));
    }

    [Fact]
    public async Task AModerator_DeletesAMessageOfAPrivateChat_OnlyOfAUserBelowThem()
    {
        await Report(Alice, Direct, DirectMessage);
        AddMessage(Channel, 33, Chief, "from the chief");
        await Report(Alice, Channel, 33);
        _chats.Setup(c => c.DeleteMessageAsync(It.IsAny<int>(), It.IsAny<int>(), Mod, It.IsAny<Func<int, Task<bool>>>()))
            .Returns(async (int chatId, int _, int _, Func<int, Task<bool>> mayDelete) =>
                await mayDelete(chatId == Direct ? Bob : Chief) ? null : ErrorCode.InsufficientPermissions);

        var all = await _reports.ListAsync(Mod);
        Assert.Equal(ErrorCode.InsufficientPermissions, (await _reports.DeleteMessageAsync(Mod, all[0].Id)).Error);

        var (error, report) = await _reports.DeleteMessageAsync(Mod, all[1].Id);
        Assert.Null(error);
        Assert.True(report!.Message!.IsDeleted);
        Assert.Equal("threat", report.Message.Text);
        Assert.Null(report.Message.ChatName);
        Assert.Null(report.ClosedAt);
    }

    [Fact]
    public async Task AMessageDeletedByItsAuthor_IsMarkedInTheReport()
    {
        await Report(Alice);
        _told.Clear();
        await _reports.HandleAsync(new ChatSessionMessageDeletedEvent(Channel, ChannelMessage, 5));
        await _reports.HandleAsync(new ChatSessionMessageDeletedEvent(Channel, ChannelMessage, 5));
        Assert.True(Assert.Single(_told).Report.Message!.IsDeleted);

        var id = (await _reports.ListAsync(Mod)).Single().Id;
        Assert.Null((await _reports.DeleteMessageAsync(Mod, id)).Error);
        _chats.Verify(c => c.DeleteMessageAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(),
            It.IsAny<Func<int, Task<bool>>>()), Times.Never);
    }

    [Fact]
    public async Task TheReducedImage_IsKeptForModerators_UntilTheReportIsRemoved()
    {
        await _uploads.AddAsync(new MediaUploadModel("preview", Coordinator, Bob, Channel, MediaUploadKind.ImagePreview,
            "image/webp", 50, MediaUploadState.Attached, _clock.Now, ChannelMessage));
        AddMessage(Channel, ChannelMessage, Bob, "look", "preview");
        await Report(Alice);

        var report = (await _reports.ListAsync(Mod)).Single();
        var file = Assert.Single(report.Message!.Files);
        Assert.Equal(("cat.png", 500L), (file.FileName, file.Size));
        Assert.StartsWith(MediaEndpoints.Reports + "/", file.PreviewUrl);
        var uploadId = file.PreviewUrl!.Split('/')[^1];
        Assert.NotEqual("preview", uploadId);

        // It outlives the message and the cleaning of uploads nobody took
        await _uploads.RemoveByMessageAsync(ChannelMessage);
        await _uploads.RemoveUnattachedAsync(Coordinator, _clock.Now.AddDays(1));
        Assert.Equal("image/webp", (await _reports.OpenPreviewAsync(Mod, uploadId))!.MimeType);
        Assert.Null(await _reports.OpenPreviewAsync(Alice, uploadId));

        await _reports.SetClosedAsync(Mod, report.Id, true);
        _clock.Now += ReportService.ClosedLifetime + TimeSpan.FromDays(1);
        Assert.Empty(await _reports.ListAsync(Mod));
        Assert.Null(await _uploads.GetAsync(uploadId));
        _storage.Verify(s => s.DeleteAsync(uploadId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task TheControlPanel_ActsAsTheSystemUser()
    {
        // As the real permissions answer for it
        _permissions.Setup(p => p.HighestPositionOfAsync(UserModel.SystemUserId)).ReturnsAsync(int.MaxValue);
        await _reports.ReportUserAsync(Alice, Chief, ReportReason.Abuse, null);

        var report = Assert.Single(await _reports.ListAsync(UserModel.SystemUserId));
        var (error, closed) = await _reports.SetClosedAsync(UserModel.SystemUserId, report.Id, true);

        Assert.Null(error);
        Assert.NotNull(closed!.ClosedAt);
    }

    [Fact]
    public async Task AnImageThatCannotBeCopied_DoesNotStopTheReport()
    {
        AddMessage(Channel, ChannelMessage, Bob, "look", "gone");
        Assert.Null(await Report(Alice));
        Assert.Null((await _reports.ListAsync(Mod)).Single().Message!.Files.Single().PreviewUrl);
    }

    [Fact]
    public async Task OneUser_HasOnlySoManyOpenReports()
    {
        for (var i = 0; i < Limits.OpenReportsPerUserMaxCount; i++)
        {
            AddMessage(Channel, 100 + i, Bob, "spam");
            Assert.Null(await Report(Alice, Channel, 100 + i));
        }
        Assert.Equal(ErrorCode.TooManyReports, await Report(Alice));
        // What is reported already can still be said otherwise, and others are not held back
        Assert.Null(await Report(Alice, Channel, 100, ReportReason.Abuse));
        Assert.Null(await Report(Carol));
    }
}
