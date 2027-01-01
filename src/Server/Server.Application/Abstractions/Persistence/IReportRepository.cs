using Server.Core.Models.Moderation;

namespace Server.Application.Abstractions.Persistence;

public interface IReportRepository
{
    /// <summary>All open reports and the <paramref name="closedCount"/> closed last, the newest first.</summary>
    Task<IReadOnlyList<Report>> GetListAsync(string coordinatorInstanceId, int closedCount);

    Task<Report?> GetAsync(string coordinatorInstanceId, int id);

    /// <summary>The open report about the message, or about the user when there is no message.</summary>
    Task<Report?> FindOpenAsync(string coordinatorInstanceId, int targetUserId, int? messageId);

    /// <summary>How many open reports the user has a complaint in.</summary>
    Task<int> CountOpenOfAsync(string coordinatorInstanceId, int reporterUserId);

    /// <returns>The report with its id.</returns>
    Task<Report> AddAsync(Report report);

    /// <summary>Adds the complaint in place of the one its user had in the report.</summary>
    Task SetComplaintAsync(int reportId, ReportComplaint complaint);

    Task SetClosedAsync(int reportId, DateTimeOffset? closedAt, int? closedByUserId);

    /// <summary>Marks the message deleted in the reports about it.</summary>
    /// <returns>The reports that changed.</returns>
    Task<IReadOnlyList<int>> MarkMessageDeletedAsync(string coordinatorInstanceId, int messageId);

    /// <summary>Removes the reports closed before the time.</summary>
    /// <returns>The uploads that belonged to them.</returns>
    Task<IReadOnlyList<string>> RemoveClosedAsync(string coordinatorInstanceId, DateTimeOffset closedBefore);
}
