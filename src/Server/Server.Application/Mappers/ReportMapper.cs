using Server.Core.Models.Moderation;
using Server.Core.Models.User;
using Shared.Models.DataTransferObjects;
using Shared.Models.Media;

namespace Server.Application.Mappers;

public static class ReportMapperExtensions
{
    /// <param name="userOf">The user with the id; null for a deleted one.</param>
    public static ReportDTO ToDto(this Report report, Func<int, UserModel?> userOf) => new(
        report.Id,
        report.TargetUserId,
        userOf(report.TargetUserId)?.ToDto(),
        report.Message?.ToDto(),
        report.Complaints.Select(complaint => new ReportComplaintDTO(complaint.UserId,
            userOf(complaint.UserId)?.ToDto(), complaint.Reason, complaint.Comment, complaint.CreatedAt)).ToList(),
        report.CreatedAt,
        report.ClosedAt,
        report.ClosedByUserId is { } closedBy ? userOf(closedBy)?.ToDto() : null);

    private static ReportedMessageDTO ToDto(this ReportedMessage message) => new(message.ChatId, message.MessageId,
        message.ChatKind, message.ChatName, message.Text, message.SentAt, message.IsDeleted,
        message.Files.Select(file => new ReportedFileDTO(file.FileName, file.MimeType, file.Size,
            file.PreviewUploadId is { } id ? $"{MediaEndpoints.Reports}/{id}" : null)).ToList());
}
