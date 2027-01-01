using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Server.Database.Entities;
using Shared.Validation;

namespace Server.Database.Configurations;

/// <summary>
/// The users are not foreign keys, as in messages: a report stays when the reported user or a reporter is deleted.
/// </summary>
public class ReportConfiguration : IEntityTypeConfiguration<ReportEntity>,
    IEntityTypeConfiguration<ReportComplaintEntity>, IEntityTypeConfiguration<ReportFileEntity>
{
    public void Configure(EntityTypeBuilder<ReportEntity> builder)
    {
        builder.ToTable("Reports");
        builder.Property(x => x.CoordinatorInstanceId).HasMaxLength(36);
        builder.Property(x => x.ChatName).HasMaxLength(200);
        builder.HasIndex(x => new { x.CoordinatorInstanceId, x.ClosedAt });
        builder.HasIndex(x => x.MessageId);
        builder.HasMany(x => x.Files).WithOne().HasForeignKey(x => x.ReportId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.Complaints).WithOne().HasForeignKey(x => x.ReportId).OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<ReportComplaintEntity> builder)
    {
        builder.ToTable("ReportComplaints");
        builder.HasKey(x => new { x.ReportId, x.UserId });
        builder.HasIndex(x => x.UserId);
        builder.Property(x => x.Comment).HasMaxLength(Limits.ReportCommentMaxLength);
    }

    public void Configure(EntityTypeBuilder<ReportFileEntity> builder)
    {
        builder.ToTable("ReportFiles");
        builder.Property(x => x.MimeType).HasMaxLength(Limits.MimeTypeMaxLength);
        builder.Property(x => x.PreviewUploadId).HasMaxLength(32);
    }
}
