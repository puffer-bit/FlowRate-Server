using Server.Application.Abstractions.Media;
using Server.Application.Abstractions.Persistence;
using Server.Core.Models.Coordinator.Settings;
using Server.Core.Models.Media;
using Server.Core.Models.TextChat.Messages;
using Server.Core.Models.TextChat.Messages.Content;
using Shared.Enums;

namespace Server.Application.Coordinator.Sessions.Chat;

/// <summary>
/// Copies the files of a message for a forwarded one. An upload belongs to one message and is deleted with it, so
/// the other message needs uploads of its own.
/// </summary>
internal sealed class ChatAttachmentCopier(
    IMediaUploadRepository uploads,
    IMediaStorage storage,
    string coordinatorInstanceId,
    Func<CoordinatorMediaSettings> mediaSettings)
{
    /// <returns>The attachments with the new uploads, which wait for a message, or why they were not copied.</returns>
    public async Task<(ErrorCode? result, IReadOnlyList<ChatImageContentModel> images,
        IReadOnlyList<ChatFileContentModel> files)> CopyAsync(ChatMessageModel message, int chatId, int ownerUserId)
    {
        var originals = new List<MediaUploadModel>();
        foreach (var id in UploadsOf(message.Images, message.Files))
        {
            if (await uploads.GetAsync(id) is not { State: MediaUploadState.Attached } upload)
                return (ErrorCode.AttachmentInvalid, [], []);
            originals.Add(upload);
        }

        var settings = mediaSettings();
        if (originals.Count > 0 && settings.IsStorageLimited
            && await uploads.GetTotalSizeAsync(coordinatorInstanceId) + originals.Sum(upload => upload.Size)
            > settings.StorageQuotaBytes)
            return (ErrorCode.StorageFull, [], []);

        var copies = new Dictionary<string, string>();
        try
        {
            foreach (var original in originals)
            {
                var copyId = copies[original.Id] = Guid.NewGuid().ToString("n");
                // Recorded before the file is there: what a stopped server leaves behind is cleaned up by the record
                await uploads.AddAsync(original with
                {
                    Id = copyId, OwnerUserId = ownerUserId, ChatId = chatId, MessageId = null,
                    State = MediaUploadState.Completed, CreatedAt = DateTimeOffset.UtcNow
                });
                if (await storage.CopyAsync(original.Id, copyId))
                    continue;

                await RemoveAsync(copies.Values);
                return (ErrorCode.AttachmentInvalid, [], []);
            }
        }
        catch
        {
            await RemoveAsync(copies.Values);
            throw;
        }

        return (null,
            message.Images.Select(image => image with
            {
                Id = 0, UploadId = copies[image.UploadId], PreviewUploadId = copies[image.PreviewUploadId]
            }).ToList(),
            message.Files.Select(file => file with
            {
                Id = 0, UploadId = copies[file.UploadId],
                PreviewUploadId = file.PreviewUploadId is { } preview ? copies[preview] : null
            }).ToList());
    }

    /// <summary>Takes back the copies no message has taken.</summary>
    public async Task RemoveUnattachedAsync(IReadOnlyList<ChatImageContentModel> images,
        IReadOnlyList<ChatFileContentModel> files)
    {
        foreach (var id in UploadsOf(images, files))
            if (await uploads.GetAsync(id) is { State: not MediaUploadState.Attached })
                await RemoveAsync([id]);
    }

    private async Task RemoveAsync(IEnumerable<string> ids)
    {
        foreach (var id in ids)
        {
            await storage.DeleteAsync(id);
            await uploads.RemoveAsync(id);
        }
    }

    private static IEnumerable<string> UploadsOf(IReadOnlyList<ChatImageContentModel> images,
        IReadOnlyList<ChatFileContentModel> files) =>
        images.SelectMany(image => new[] { image.UploadId, image.PreviewUploadId })
            .Concat(files.SelectMany(file => file.PreviewUploadId is { } preview
                ? new[] { file.UploadId, preview }
                : [file.UploadId]));
}
