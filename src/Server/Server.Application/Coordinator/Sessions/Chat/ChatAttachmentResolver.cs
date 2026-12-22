using Microsoft.Extensions.Logging;
using Server.Application.Abstractions.Media;
using Server.Application.Abstractions.Persistence;
using Server.Application.Coordinator.Media;
using Server.Core.Models.Coordinator.Settings;
using Server.Core.Models.Media;
using Server.Core.Models.TextChat;
using Server.Core.Models.TextChat.Messages.Content;
using Shared.Enums;
using Shared.Models.Requests.SessionActions.ChatSession.Models;
using Shared.Validation;

namespace Server.Application.Coordinator.Sessions.Chat;

/// <summary>
/// Turns the uploads a new message names into its attachments: only finished uploads of its sender to that chat,
/// within what the coordinator takes.
/// </summary>
/// <param name="mediaSettings">The current settings, which say whether media may go uncompressed.</param>
internal sealed class ChatAttachmentResolver(
    ILogger logger,
    IMediaUploadRepository uploads,
    IMediaStorage storage,
    string coordinatorInstanceId,
    Func<CoordinatorMediaSettings> mediaSettings)
{
    /// <returns>The attachments of the message, or why it cannot be sent with them.</returns>
    public async Task<(ErrorCode? result, IReadOnlyList<ChatImageContentModel> images,
        IReadOnlyList<ChatFileContentModel> files)> ResolveAsync(
        ChatSessionModel chat, NewChatMessageModel message, int senderUserId)
    {
        if (message.Files.Count == 0)
            return (null, [], []);

        if (!chat.Options.IsAttachmentsAllowed)
            return (ErrorCode.AttachmentsNotAllowed, [], []);

        // Images and other files are stored apart
        var newImages = message.Files.OfType<NewChatImageModel>().ToList();
        var newFiles = message.Files.Where(file => file is not NewChatImageModel).ToList();

        var images = new List<ChatImageContentModel>(newImages.Count);
        foreach (var image in newImages)
        {
            var original = await GetUploadAsync(image.UploadId, chat.Id, senderUserId, MediaUploadKind.Image);
            // The validator makes sure an image has its reduced copy
            var preview = await GetUploadAsync(image.PreviewUploadId!, chat.Id, senderUserId, MediaUploadKind.ImagePreview);
            if (original == null || preview == null)
                return (ErrorCode.AttachmentInvalid, [], []);

            if (original.State != MediaUploadState.Completed || preview.State != MediaUploadState.Completed)
                return (original.State == MediaUploadState.Attached || preview.State == MediaUploadState.Attached
                    ? ErrorCode.AttachmentInvalid
                    : ErrorCode.AttachmentNotReady, [], []);

            if (await CheckImageSizeAsync(original) is { } rejection)
                return (rejection, [], []);

            images.Add(new ChatImageContentModel
            {
                Id = 0,
                FileName = image.FileName,
                Description = image.Description,
                Size = original.Size,
                MimeType = original.MimeType,
                Width = image.Width,
                Height = image.Height,
                UploadId = original.Id,
                PreviewUploadId = preview.Id
            });
        }

        var files = new List<ChatFileContentModel>(newFiles.Count);
        foreach (var file in newFiles)
        {
            var upload = await GetUploadAsync(file.UploadId, chat.Id, senderUserId, MediaUploadKind.File);
            if (upload == null || upload.State == MediaUploadState.Attached)
                return (ErrorCode.AttachmentInvalid, [], []);
            if (upload.State != MediaUploadState.Completed)
                return (ErrorCode.AttachmentNotReady, [], []);

            if (await CheckVideoAsync(upload, file.FileName) is { } rejection)
                return (rejection, [], []);

            var isVideo = VideoDimensions.IsVideo(upload.MimeType, file.FileName);
            MediaUploadModel? preview = null;
            if (file.PreviewUploadId != null)
            {
                // Only a video is shown by a frame
                preview = isVideo
                    ? await GetUploadAsync(file.PreviewUploadId, chat.Id, senderUserId, MediaUploadKind.ImagePreview)
                    : null;
                if (preview == null || preview.State == MediaUploadState.Attached)
                    return (ErrorCode.AttachmentInvalid, [], []);
                if (preview.State != MediaUploadState.Completed)
                    return (ErrorCode.AttachmentNotReady, [], []);
            }

            files.Add(new ChatFileContentModel
            {
                Id = 0,
                FileName = file.FileName,
                Size = upload.Size,
                MimeType = upload.MimeType,
                UploadId = upload.Id,
                Video = isVideo ? await ReadVideoAsync(upload, preview) : null,
                PreviewUploadId = preview?.Id
            });
        }

        return (null, images, files);
    }

    /// <summary>
    /// Refuses an image larger than the coordinator takes uncompressed, by the sides in its header.
    /// </summary>
    private async Task<ErrorCode?> CheckImageSizeAsync(MediaUploadModel upload)
    {
        var settings = mediaSettings();
        if (settings.AllowOriginalImages)
            return null;

        await using var content = await storage.OpenReadAsync(upload.Id);
        if (content == null || await ImageDimensions.ReadAsync(content, upload.MimeType) is not var (width, height))
            return ErrorCode.AttachmentInvalid;

        return Math.Max(width, height) > settings.ImageMaxSide ? ErrorCode.ImageNotCompressed : null;
    }

    /// <summary>
    /// Refuses a video the coordinator does not take uncompressed: one that is not an MP4, or is larger or
    /// of a higher bitrate than its compressed videos, by the index of the file.
    /// </summary>
    private async Task<ErrorCode?> CheckVideoAsync(MediaUploadModel upload, string fileName)
    {
        var settings = mediaSettings();
        if (settings.AllowOriginalVideos || !VideoDimensions.IsVideo(upload.MimeType, fileName))
            return null;

        await using var content = await storage.OpenReadAsync(upload.Id);
        if (content == null)
            return ErrorCode.AttachmentInvalid;
        if (await VideoDimensions.ReadAsync(content) is not var (width, height, duration))
            return ErrorCode.VideoNotCompressed;

        if (Math.Min(width, height) > settings.VideoMaxSide)
            return ErrorCode.VideoNotCompressed;

        // A video of a moment is mostly its first keyframe, so its bitrate says nothing
        var kbps = duration >= TimeSpan.FromSeconds(2) ? upload.Size * 8 / duration.TotalSeconds / 1000 : 0;
        return kbps > Limits.ChatVideoMaxKbps(settings.VideoMaxSide) ? ErrorCode.VideoNotCompressed : null;
    }

    /// <summary>
    /// What a video is shown with before it is played: the sides and the length from the index of the file,
    /// turned as its frame is, since the index gives them before the rotation; the sides of the frame
    /// when the file has no index that can be read.
    /// </summary>
    private async Task<ChatFileVideoModel> ReadVideoAsync(MediaUploadModel upload, MediaUploadModel? preview)
    {
        (int Width, int Height, TimeSpan Duration)? index = null;
        (int Width, int Height)? frame = null;
        try
        {
            await using (var content = await storage.OpenReadAsync(upload.Id))
                if (content != null)
                    index = await VideoDimensions.ReadAsync(content);
            if (preview != null)
            {
                await using var content = await storage.OpenReadAsync(preview.Id);
                if (content != null)
                    frame = await ImageDimensions.ReadAsync(content, preview.MimeType);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            logger.LogWarning(e, "Reading the size of video {UploadId} failed.", upload.Id);
        }

        if (index is not var (width, height, duration))
            return new ChatFileVideoModel(frame?.Width ?? 0, frame?.Height ?? 0, null);
        if (frame is var (frameWidth, frameHeight) && frameWidth > frameHeight != width > height && frameWidth != frameHeight)
            (width, height) = (height, width);
        return new ChatFileVideoModel(width, height, duration);
    }

    private async Task<MediaUploadModel?> GetUploadAsync(string id, int chatId, int ownerUserId, MediaUploadKind kind)
    {
        var upload = await uploads.GetAsync(id.ToLowerInvariant());
        return upload != null
               && upload.CoordinatorInstanceId == coordinatorInstanceId
               && upload.ChatId == chatId
               && upload.IsOwnedBy(ownerUserId)
               && upload.Kind == kind
            ? upload
            : null;
    }
}
