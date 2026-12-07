using Microsoft.EntityFrameworkCore;
using Server.Application.Abstractions.Persistence;
using Server.Core.Models.Certificates;
using Server.Database;
using Server.Database.Entities;

namespace Server.Infrastructure.Database.Repositories;

public class CertificateSettingsRepository(IDbContextFactory<ServerDbContext> contextFactory)
    : ICertificateSettingsRepository
{
    private const int AcmeRowId = 1;

    public async Task<IReadOnlyList<CertificateSettings>> GetAllAsync(CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var entities = await context.CertificateSettings.AsNoTracking().ToListAsync(ct);
        return entities.Select(ToModel).ToList();
    }

    public async Task<CertificateSettings> GetAsync(string owner, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var entity = await context.CertificateSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Owner == owner, ct);
        return entity == null ? CertificateSettings.Default(owner) : ToModel(entity);
    }

    public async Task SaveAsync(CertificateSettings settings, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var entity = await context.CertificateSettings.FirstOrDefaultAsync(x => x.Owner == settings.Owner, ct);
        if (entity == null)
        {
            entity = new CertificateSettingsEntity { Owner = settings.Owner };
            context.CertificateSettings.Add(entity);
        }

        entity.Source = settings.Source;
        entity.CertificatePath = settings.CertificatePath;
        entity.KeyPath = settings.KeyPath;
        entity.Domain = settings.Domain;
        entity.AcmeLastAttemptAt = settings.AcmeLastAttemptAt;
        entity.AcmeLastError = Truncate(settings.AcmeLastError, 1024);
        await context.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(string owner, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        await context.CertificateSettings.Where(x => x.Owner == owner).ExecuteDeleteAsync(ct);
    }

    public async Task<AcmeSettings> GetAcmeAsync(CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var entity = await context.AcmeSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == AcmeRowId, ct);
        return entity == null
            ? AcmeSettings.Defaults
            : new AcmeSettings(entity.Email, entity.UseStaging, entity.ChallengePort, entity.TermsAccepted);
    }

    public async Task SaveAcmeAsync(AcmeSettings settings, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var entity = await context.AcmeSettings.FirstOrDefaultAsync(x => x.Id == AcmeRowId, ct);
        if (entity == null)
        {
            entity = new AcmeSettingsEntity { Id = AcmeRowId };
            context.AcmeSettings.Add(entity);
        }

        entity.Email = settings.Email;
        entity.UseStaging = settings.UseStaging;
        entity.ChallengePort = settings.ChallengePort;
        entity.TermsAccepted = settings.TermsAccepted;
        await context.SaveChangesAsync(ct);
    }

    private static CertificateSettings ToModel(CertificateSettingsEntity entity) => new(entity.Owner, entity.Source,
        entity.CertificatePath, entity.KeyPath, entity.Domain, entity.AcmeLastAttemptAt, entity.AcmeLastError);

    private static string? Truncate(string? text, int length) =>
        text == null || text.Length <= length ? text : text[..length];
}
