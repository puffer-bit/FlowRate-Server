using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Server.Database.Entities;

namespace Server.Database.Configurations;

public class CertificateSettingsConfiguration : IEntityTypeConfiguration<CertificateSettingsEntity>
{
    public void Configure(EntityTypeBuilder<CertificateSettingsEntity> builder)
    {
        builder.ToTable("CertificateSettings");
        builder.HasKey(x => x.Owner);
    }
}

public class AcmeSettingsConfiguration : IEntityTypeConfiguration<AcmeSettingsEntity>
{
    public void Configure(EntityTypeBuilder<AcmeSettingsEntity> builder)
    {
        builder.ToTable("AcmeSettings");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
    }
}
