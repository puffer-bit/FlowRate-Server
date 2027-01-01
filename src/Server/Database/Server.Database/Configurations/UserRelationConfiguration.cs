using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Server.Database.Entities;

namespace Server.Database.Configurations;

public class UserRelationConfiguration : IEntityTypeConfiguration<UserRelationEntity>
{
    public void Configure(EntityTypeBuilder<UserRelationEntity> builder)
    {
        builder.ToTable("UserRelations");
        builder.HasKey(x => new { x.OwnerUserId, x.TargetUserId });
        builder.HasIndex(x => x.TargetUserId);
        // Deleting either of the two takes the row along
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(x => x.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>()
            .WithMany()
            .HasForeignKey(x => x.TargetUserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
