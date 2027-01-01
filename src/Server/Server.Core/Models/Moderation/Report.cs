using Shared.Enums;

namespace Server.Core.Models.Moderation;

/// <summary>
/// What users reported about one message, or about one user. The message is kept as it was when it was first
/// reported. <see cref="Id"/> is 0 until the report is stored.
/// </summary>
public sealed record Report(
    int Id,
    string CoordinatorInstanceId,
    int TargetUserId,
    ReportedMessage? Message,
    IReadOnlyList<ReportComplaint> Complaints,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ClosedAt = null,
    int? ClosedByUserId = null)
{
    public bool IsOpen => ClosedAt == null;
}

/// <param name="ChatName">Null for a direct chat.</param>
public sealed record ReportedMessage(
    int ChatId,
    int MessageId,
    ChatKind ChatKind,
    string? ChatName,
    string? Text,
    DateTimeOffset SentAt,
    bool IsDeleted,
    IReadOnlyList<ReportedFile> Files);

/// <param name="PreviewUploadId">A copy of the reduced image, or of the frame of a video, that belongs to the report.</param>
public sealed record ReportedFile(string FileName, string MimeType, long Size, string? PreviewUploadId);

public sealed record ReportComplaint(int UserId, ReportReason Reason, string? Comment, DateTimeOffset CreatedAt);
