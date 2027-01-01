using Microsoft.EntityFrameworkCore;
using Server.Application.Abstractions.Persistence;
using Server.Core.Models.Moderation;
using Server.Database;
using Server.Database.Entities;

namespace Server.Infrastructure.Database.Repositories;

public class ReportRepository(IDbContextFactory<ServerDbContext> contextFactory) : IReportRepository
{
    public async Task<IReadOnlyList<Report>> GetListAsync(string coordinatorInstanceId, int closedCount)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        var reports = Of(context, coordinatorInstanceId);
        var open = await reports.Where(x => x.ClosedAt == null).OrderByDescending(x => x.Id).ToListAsync();
        var closed = await reports.Where(x => x.ClosedAt != null).OrderByDescending(x => x.ClosedAt)
            .ThenByDescending(x => x.Id).Take(closedCount).ToListAsync();
        return open.Concat(closed).Select(ToModel).ToList();
    }

    public async Task<Report?> GetAsync(string coordinatorInstanceId, int id)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        var entity = await Of(context, coordinatorInstanceId).FirstOrDefaultAsync(x => x.Id == id);
        return entity == null ? null : ToModel(entity);
    }

    public async Task<Report?> FindOpenAsync(string coordinatorInstanceId, int targetUserId, int? messageId)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        var entity = await Of(context, coordinatorInstanceId).FirstOrDefaultAsync(x =>
            x.ClosedAt == null && x.TargetUserId == targetUserId && x.MessageId == messageId);
        return entity == null ? null : ToModel(entity);
    }

    public async Task<int> CountOpenOfAsync(string coordinatorInstanceId, int reporterUserId)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        return await context.Reports.CountAsync(x => x.CoordinatorInstanceId == coordinatorInstanceId
                                                     && x.ClosedAt == null
                                                     && x.Complaints.Any(c => c.UserId == reporterUserId));
    }

    public async Task<Report> AddAsync(Report report)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        var message = report.Message;
        var entity = new ReportEntity
        {
            CoordinatorInstanceId = report.CoordinatorInstanceId,
            TargetUserId = report.TargetUserId,
            CreatedAt = report.CreatedAt,
            ClosedAt = report.ClosedAt,
            ClosedByUserId = report.ClosedByUserId,
            MessageId = message?.MessageId,
            ChatId = message?.ChatId,
            ChatKind = message?.ChatKind,
            ChatName = message?.ChatName,
            Text = message?.Text,
            SentAt = message?.SentAt,
            IsMessageDeleted = message?.IsDeleted ?? false,
            Files = (message?.Files ?? []).Select(file => new ReportFileEntity
            {
                FileName = file.FileName, MimeType = file.MimeType, Size = file.Size,
                PreviewUploadId = file.PreviewUploadId
            }).ToList(),
            Complaints = report.Complaints.Select(complaint => new ReportComplaintEntity
            {
                UserId = complaint.UserId, Reason = complaint.Reason, Comment = complaint.Comment,
                CreatedAt = complaint.CreatedAt
            }).ToList()
        };
        context.Reports.Add(entity);
        await context.SaveChangesAsync();
        return report with { Id = entity.Id };
    }

    public async Task SetComplaintAsync(int reportId, ReportComplaint complaint)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        var entity = await context.ReportComplaints.FindAsync(reportId, complaint.UserId);
        if (entity == null)
            context.ReportComplaints.Add(entity = new ReportComplaintEntity
            {
                ReportId = reportId, UserId = complaint.UserId
            });
        entity.Reason = complaint.Reason;
        entity.Comment = complaint.Comment;
        entity.CreatedAt = complaint.CreatedAt;
        await context.SaveChangesAsync();
    }

    public async Task SetClosedAsync(int reportId, DateTimeOffset? closedAt, int? closedByUserId)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        await context.Reports.Where(x => x.Id == reportId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.ClosedAt, closedAt)
            .SetProperty(x => x.ClosedByUserId, closedByUserId));
    }

    public async Task<IReadOnlyList<int>> MarkMessageDeletedAsync(string coordinatorInstanceId, int messageId)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        var ids = await context.Reports
            .Where(x => x.CoordinatorInstanceId == coordinatorInstanceId && x.MessageId == messageId
                        && !x.IsMessageDeleted)
            .Select(x => x.Id).ToListAsync();
        if (ids.Count > 0)
            await context.Reports.Where(x => ids.Contains(x.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsMessageDeleted, true));
        return ids;
    }

    public async Task<IReadOnlyList<string>> RemoveClosedAsync(string coordinatorInstanceId,
        DateTimeOffset closedBefore)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        var old = await context.Reports.Include(x => x.Files)
            .Where(x => x.CoordinatorInstanceId == coordinatorInstanceId && x.ClosedAt != null
                        && x.ClosedAt < closedBefore)
            .ToListAsync();
        if (old.Count == 0)
            return [];
        context.Reports.RemoveRange(old);
        await context.SaveChangesAsync();
        return old.SelectMany(x => x.Files).Select(x => x.PreviewUploadId).OfType<string>().ToList();
    }

    private static IQueryable<ReportEntity> Of(ServerDbContext context, string coordinatorInstanceId) =>
        context.Reports.AsNoTracking().AsSplitQuery().Include(x => x.Files).Include(x => x.Complaints)
            .Where(x => x.CoordinatorInstanceId == coordinatorInstanceId);

    private static Report ToModel(ReportEntity entity) => new(entity.Id, entity.CoordinatorInstanceId,
        entity.TargetUserId,
        entity.MessageId is { } messageId
            ? new ReportedMessage(entity.ChatId ?? 0, messageId, entity.ChatKind ?? default, entity.ChatName,
                entity.Text, entity.SentAt ?? entity.CreatedAt, entity.IsMessageDeleted,
                entity.Files.OrderBy(file => file.Id).Select(file =>
                    new ReportedFile(file.FileName, file.MimeType, file.Size, file.PreviewUploadId)).ToList())
            : null,
        entity.Complaints.OrderBy(complaint => complaint.CreatedAt).ThenBy(complaint => complaint.UserId)
            .Select(complaint => new ReportComplaint(complaint.UserId, complaint.Reason, complaint.Comment,
                complaint.CreatedAt)).ToList(),
        entity.CreatedAt, entity.ClosedAt, entity.ClosedByUserId);
}
