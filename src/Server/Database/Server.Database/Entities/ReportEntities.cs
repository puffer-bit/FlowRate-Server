using Shared.Enums;

namespace Server.Database.Entities;

public class ReportEntity
{
    public int Id { get; set; }
    public required string CoordinatorInstanceId { get; set; }
    public int TargetUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public int? ClosedByUserId { get; set; }

    // The reported message; none when the user is reported
    public int? MessageId { get; set; }
    public int? ChatId { get; set; }
    public ChatKind? ChatKind { get; set; }
    public string? ChatName { get; set; }
    public string? Text { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public bool IsMessageDeleted { get; set; }

    public List<ReportFileEntity> Files { get; set; } = [];
    public List<ReportComplaintEntity> Complaints { get; set; } = [];
}

public class ReportComplaintEntity
{
    public int ReportId { get; set; }
    public int UserId { get; set; }
    public ReportReason Reason { get; set; }
    public string? Comment { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class ReportFileEntity
{
    public int Id { get; set; }
    public int ReportId { get; set; }
    public required string FileName { get; set; }
    public required string MimeType { get; set; }
    public long Size { get; set; }
    public string? PreviewUploadId { get; set; }
}
