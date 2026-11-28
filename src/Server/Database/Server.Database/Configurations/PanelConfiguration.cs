using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Server.Database.Entities;

namespace Server.Database.Configurations;

public class PanelAccountConfiguration : IEntityTypeConfiguration<PanelAccountEntity>
{
    public void Configure(EntityTypeBuilder<PanelAccountEntity> builder)
    {
        builder.ToTable("PanelAccounts");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.NormalizedUsername).IsUnique();
    }
}

public class PanelSessionConfiguration : IEntityTypeConfiguration<PanelSessionEntity>
{
    public void Configure(EntityTypeBuilder<PanelSessionEntity> builder)
    {
        builder.ToTable("PanelSessions");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.TokenHash).IsUnique();
        builder.HasIndex(x => x.AccountId);
        builder.HasOne<PanelAccountEntity>()
            .WithMany()
            .HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
