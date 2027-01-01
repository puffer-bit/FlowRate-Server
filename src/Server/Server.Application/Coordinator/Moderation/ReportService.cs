using Microsoft.Extensions.Logging;
using Server.Application.Abstractions.Media;
using Server.Application.Abstractions.Persistence;
using Server.Application.Coordinator.Events;
using Server.Application.Coordinator.Media;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Roles;
using Server.Application.Coordinator.Sessions.Chat;
using Server.Application.Coordinator.Users;
using Server.Application.Mappers;
using Server.Core.Models.Coordinator.Settings;
using Server.Core.Models.Media;
using Server.Core.Models.Moderation;
using Server.Core.Models.TextChat;
using Server.Core.Models.TextChat.Messages;
using Server.Core.Models.User;
using Shared.Enums;
using Shared.Models.DataTransferObjects;
using Shared.Models.Notifications.CoordinatorInfo;
using Shared.Validation;

namespace Server.Application.Coordinator.Moderation;

/// <summary>
/// The reports of a coordinator: users report messages and each other, and those with the permission
/// ManageReports look through them, as the control panel does in the name of the system user. A report about a
/// moderator does not exist for that moderator.
/// </summary>
public sealed class ReportService(
    ILogger logger,
    IReportRepository repository,
    IMediaUploadRepository uploads,
    IMediaStorage storage,
    IChatSessionManager chats,
    IUserManager users,
    ICoordinatorPermissions permissions,
    IMessageSender sender,
    Func<CoordinatorMediaSettings> mediaSettings,
    string coordinatorInstanceId,
    TimeProvider time) : IEventHandler<ChatSessionMessageDeletedEvent>
{
    /// <summary>How many closed reports are listed next to the open ones.</summary>
    public const int ListedClosedCount = 100;

    /// <summary>How long a closed report is kept.</summary>
    public static readonly TimeSpan ClosedLifetime = TimeSpan.FromDays(90);

    // One change at a time, so that two reports about one message at once do not become two
    private readonly AsyncLock _changes = new();

    public Task<ErrorCode?> ReportMessageAsync(int userId, int chatId, int messageId, ReportReason reason,
        string? comment) =>
        logger.GuardAsync("reporting a message", async () =>
        {
            // A chat the user may not see is answered like one that is not there
            if (!chats.TryGetSession(chatId, out var chat) || !MaySee(chat, userId))
                return ErrorCode.MessageNotFound;
            var (error, message) = await chats.FetchMessageAsync(chatId, messageId);
            if (error != null)
                return error;
            if (message is not { IsDeleted: false, IsSystem: false })
                return ErrorCode.MessageNotFound;
            return await AddAsync(userId, message.SenderUserId, reason, comment, chat, message);
        });

    public Task<ErrorCode?> ReportUserAsync(int userId, int targetUserId, ReportReason reason, string? comment) =>
        logger.GuardAsync("reporting a user", async () =>
            await users.GetUserAsync(targetUserId) is not { IsSystem: false }
                ? ErrorCode.UserNotFound
                : await AddAsync(userId, targetUserId, reason, comment, null, null));

    private async Task<ErrorCode?> AddAsync(int userId, int targetUserId, ReportReason reason, string? comment,
        ChatSessionModel? chat, ChatMessageModel? message)
    {
        if (targetUserId == userId)
            return ErrorCode.CannotTargetSelf;
        comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (reason == ReportReason.Other && comment == null)
            return ErrorCode.InvalidValue;

        using var changing = await _changes.EnterAsync();
        var complaint = new ReportComplaint(userId, reason, comment, time.GetUtcNow());
        var report = await repository.FindOpenAsync(coordinatorInstanceId, targetUserId, message?.Id);
        if (report?.Complaints.Any(c => c.UserId == userId) != true
            && await repository.CountOpenOfAsync(coordinatorInstanceId, userId) >= Limits.OpenReportsPerUserMaxCount)
            return ErrorCode.TooManyReports;

        if (report != null)
            await repository.SetComplaintAsync(report.Id, complaint);
        else
            report = await StoreAsync(new Report(0, coordinatorInstanceId, targetUserId,
                message == null ? null : await SnapshotAsync(chat!, message, userId), [complaint], complaint.CreatedAt));

        logger.LogInformation("User {UserId} reported user {TargetUserId} in report {ReportId}.", userId,
            targetUserId, report.Id);
        await NotifyAsync(report.Id);
        return null;
    }

    /// <summary>The open reports and the last closed ones, without those about the viewer.</summary>
    public async Task<List<ReportDTO>> ListAsync(int viewerId)
    {
        await RemoveOldAsync();
        var reports = (await repository.GetListAsync(coordinatorInstanceId, ListedClosedCount))
            .Where(report => report.TargetUserId != viewerId).ToList();
        if (reports.Count == 0)
            return [];
        // All at once: one by one would be a query for each user that is not connected
        var all = await users.GetAllUsersAsync();
        return reports.Select(report => report.ToDto(id => all.GetValueOrDefault(id))).ToList();
    }

    public Task<(ErrorCode? Error, ReportDTO? Report)> SetClosedAsync(int actorId, int reportId, bool isClosed) =>
        logger.GuardAsync<ReportDTO>("closing a report", async () =>
        {
            using var changing = await _changes.EnterAsync();
            if (await FindAsync(actorId, reportId) is not { } report)
                return (ErrorCode.ReportNotFound, null);
            if (report.IsOpen != isClosed)
                return (null, await ToDtoAsync(report));
            // Meanwhile there may be a new report about the same; two open ones would be told apart by nothing
            if (!isClosed && await repository.FindOpenAsync(coordinatorInstanceId, report.TargetUserId,
                    report.Message?.MessageId) != null)
                return (ErrorCode.Conflict, null);

            await repository.SetClosedAsync(reportId, isClosed ? time.GetUtcNow() : null, isClosed ? actorId : null);
            logger.LogInformation("Report {ReportId} {Change} by {ActorId}.", reportId,
                isClosed ? "closed" : "opened again", actorId);
            return (null, await NotifyAsync(reportId));
        });

    public Task<(ErrorCode? Error, ReportDTO? Report)> DeleteMessageAsync(int actorId, int reportId) =>
        logger.GuardAsync<ReportDTO>("deleting a reported message", async () =>
        {
            if (await FindAsync(actorId, reportId) is not { Message: { } message } report)
                return (ErrorCode.ReportNotFound, null);

            if (!message.IsDeleted)
            {
                // The permissions of the chat do not matter: a moderator does not see a private one at all
                var error = await chats.DeleteMessageAsync(message.ChatId, message.MessageId, actorId,
                    async authorId => await permissions.HighestPositionOfAsync(actorId)
                                      > await permissions.HighestPositionOfAsync(authorId));
                // The author or the owner of the chat was faster
                if (error is not (null or ErrorCode.MessageNotFound or ErrorCode.ChatNotFound))
                    return (error, null);
                await MarkDeletedAsync(message.MessageId);
            }
            return (null, await ToDtoAsync(await repository.GetAsync(coordinatorInstanceId, reportId) ?? report));
        });

    /// <summary>An image kept with a report, for those who see the reports.</summary>
    public async Task<MediaFile?> OpenPreviewAsync(int userId, string uploadId, CancellationToken ct = default)
    {
        if (!permissions.Has(userId, Permission.ManageReports)
            || await uploads.GetAsync(uploadId, ct) is not
                { Kind: MediaUploadKind.ReportPreview, State: MediaUploadState.Attached } upload
            || upload.CoordinatorInstanceId != coordinatorInstanceId)
            return null;
        var content = await storage.OpenReadAsync(uploadId, ct);
        return content == null ? null : new MediaFile(content, upload.MimeType);
    }

    public Task HandleAsync(ChatSessionMessageDeletedEvent evt, CancellationToken ct = default) =>
        logger.GuardAsync("marking a reported message deleted", async () =>
        {
            await MarkDeletedAsync(evt.MessageId);
            return null;
        });

    private async Task MarkDeletedAsync(int messageId)
    {
        foreach (var id in await repository.MarkMessageDeletedAsync(coordinatorInstanceId, messageId))
            await NotifyAsync(id);
    }

    private async Task<Report?> FindAsync(int actorId, int reportId) =>
        await repository.GetAsync(coordinatorInstanceId, reportId) is { } report && report.TargetUserId != actorId
            ? report
            : null;

    private bool MaySee(ChatSessionModel chat, int userId) =>
        (!chat.IsPrivate || chat.MemberIds.Contains(userId)) && permissions.HasIn(userId, chat, Permission.ViewSessions);

    private async Task<ReportedMessage> SnapshotAsync(ChatSessionModel chat, ChatMessageModel message, int userId)
    {
        var files = new List<ReportedFile>();
        foreach (var image in message.Images)
            files.Add(new ReportedFile(image.FileName, image.MimeType, image.Size,
                await CopyPreviewAsync(image.PreviewUploadId, userId)));
        foreach (var file in message.Files)
            files.Add(new ReportedFile(file.FileName, file.MimeType, file.Size,
                file.PreviewUploadId is { } preview ? await CopyPreviewAsync(preview, userId) : null));
        return new ReportedMessage(chat.Id, message.Id, chat.Kind, chat.Kind == ChatKind.Direct ? null : chat.Name,
            message.TextContent?.Text, message.SentTime, false, files);
    }

    /// <summary>
    /// Copies a reduced image, as the files of a message are deleted with it. Only an addition to the report: without
    /// it, for want of space or of the file, the report is made all the same.
    /// </summary>
    private async Task<string?> CopyPreviewAsync(string uploadId, int userId)
    {
        string? copyId = null;
        try
        {
            if (await uploads.GetAsync(uploadId) is not { State: MediaUploadState.Attached } original)
                return null;
            var settings = mediaSettings();
            if (settings.IsStorageLimited && await uploads.GetTotalSizeAsync(coordinatorInstanceId) + original.Size
                > settings.StorageQuotaBytes)
                return null;

            copyId = Guid.NewGuid().ToString("n");
            // Recorded before the file is there: what a stopped server leaves behind is cleaned up by the record
            await uploads.AddAsync(original with
            {
                Id = copyId, OwnerUserId = userId, ChatId = null, MessageId = null,
                Kind = MediaUploadKind.ReportPreview, State = MediaUploadState.Completed, CreatedAt = time.GetUtcNow()
            });
            if (await storage.CopyAsync(original.Id, copyId))
                return copyId;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Copying image {UploadId} for a report failed.", uploadId);
        }
        if (copyId != null)
            await RemoveUploadAsync(copyId);
        return null;
    }

    private async Task<Report> StoreAsync(Report report)
    {
        var previews = (report.Message?.Files ?? []).Select(file => file.PreviewUploadId).OfType<string>().ToList();
        try
        {
            report = await repository.AddAsync(report);
        }
        catch
        {
            foreach (var id in previews)
                await RemoveUploadAsync(id);
            throw;
        }
        foreach (var id in previews)
            await uploads.MarkAttachedAsync(id);
        return report;
    }

    private async Task RemoveOldAsync()
    {
        try
        {
            foreach (var id in await repository.RemoveClosedAsync(coordinatorInstanceId,
                         time.GetUtcNow() - ClosedLifetime))
                await RemoveUploadAsync(id);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Removing old reports failed.");
        }
    }

    private async Task RemoveUploadAsync(string id)
    {
        try
        {
            await storage.DeleteAsync(id);
            await uploads.RemoveAsync(id);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Removing image {UploadId} of a report failed.", id);
        }
    }

    /// <summary>Sends the report as it is now to the connected moderators it is not about.</summary>
    private async Task<ReportDTO?> NotifyAsync(int reportId)
    {
        if (await repository.GetAsync(coordinatorInstanceId, reportId) is not { } report)
            return null;
        var dto = await ToDtoAsync(report);
        var moderators = users.GetAllConnectedUsers().Keys
            .Where(id => id != report.TargetUserId && permissions.Has(id, Permission.ManageReports)).ToList();
        if (moderators.Count > 0)
            sender.BroadcastMessage(moderators, new CoordinatorReportChangedNotification(dto));
        return dto;
    }

    private async Task<ReportDTO> ToDtoAsync(Report report)
    {
        var found = new Dictionary<int, UserModel?>();
        foreach (var id in report.Complaints.Select(complaint => complaint.UserId)
                     .Append(report.TargetUserId).Append(report.ClosedByUserId ?? report.TargetUserId).Distinct())
            found[id] = await users.GetUserAsync(id);
        return report.ToDto(id => found.GetValueOrDefault(id));
    }
}
