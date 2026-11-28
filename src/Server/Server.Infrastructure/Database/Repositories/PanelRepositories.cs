using Microsoft.EntityFrameworkCore;
using Server.Application.Abstractions.Persistence;
using Server.Core.Models.Panel;
using Server.Database;
using Server.Database.Entities;

namespace Server.Infrastructure.Database.Repositories;

public class PanelAccountRepository(IDbContextFactory<ServerDbContext> contextFactory) : IPanelAccountRepository
{
    public async Task<int> CountAsync(CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        return await context.PanelAccounts.CountAsync(ct);
    }

    public async Task<List<PanelAccount>> GetAllAsync(CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var accounts = await context.PanelAccounts.AsNoTracking().ToListAsync(ct);
        return accounts.Select(ToModel).OrderBy(account => account.Username, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<PanelAccount?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var entity = await context.PanelAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return entity == null ? null : ToModel(entity);
    }

    public async Task<PanelAccount?> GetByUsernameAsync(string username, CancellationToken ct = default)
    {
        var normalized = PanelAccount.Normalize(username);
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var entity = await context.PanelAccounts.AsNoTracking()
            .FirstOrDefaultAsync(x => x.NormalizedUsername == normalized, ct);
        return entity == null ? null : ToModel(entity);
    }

    public async Task<bool> AddAsync(PanelAccount account, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var normalized = PanelAccount.Normalize(account.Username);
        if (await context.PanelAccounts.AnyAsync(x => x.NormalizedUsername == normalized, ct))
            return false;

        var entity = new PanelAccountEntity
        {
            Id = account.Id, Username = account.Username, NormalizedUsername = normalized,
            PasswordHash = account.PasswordHash, CreatedAt = account.CreatedAt
        };
        Apply(entity, account);
        context.PanelAccounts.Add(entity);
        try
        {
            await context.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // The same name added at the same moment: the unique index lets one of them in
            return false;
        }
    }

    public async Task UpdateAsync(PanelAccount account, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var entity = await context.PanelAccounts.FirstOrDefaultAsync(x => x.Id == account.Id, ct);
        if (entity == null)
            return;
        Apply(entity, account);
        await context.SaveChangesAsync(ct);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        await context.PanelSessions.Where(x => x.AccountId == id).ExecuteDeleteAsync(ct);
        return await context.PanelAccounts.Where(x => x.Id == id).ExecuteDeleteAsync(ct) > 0;
    }

    public async Task DeleteAllAsync(CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        await context.PanelSessions.ExecuteDeleteAsync(ct);
        await context.PanelAccounts.ExecuteDeleteAsync(ct);
    }

    private static void Apply(PanelAccountEntity entity, PanelAccount account)
    {
        entity.PasswordHash = account.PasswordHash;
        entity.TwoFactorSecret = account.TwoFactorSecret;
        entity.PendingTwoFactorSecret = account.PendingTwoFactorSecret;
        entity.LastTwoFactorStep = account.LastTwoFactorStep;
        entity.LastLoginAt = account.LastLoginAt;
    }

    private static PanelAccount ToModel(PanelAccountEntity entity) => new()
    {
        Id = entity.Id,
        Username = entity.Username,
        PasswordHash = entity.PasswordHash,
        TwoFactorSecret = entity.TwoFactorSecret,
        PendingTwoFactorSecret = entity.PendingTwoFactorSecret,
        LastTwoFactorStep = entity.LastTwoFactorStep,
        CreatedAt = entity.CreatedAt,
        LastLoginAt = entity.LastLoginAt
    };
}

public class PanelSessionRepository(IDbContextFactory<ServerDbContext> contextFactory) : IPanelSessionRepository
{
    public async Task AddAsync(PanelSession session, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        context.PanelSessions.Add(new PanelSessionEntity
        {
            Id = session.Id,
            AccountId = session.AccountId,
            TokenHash = session.TokenHash,
            CreatedAt = session.CreatedAt,
            LastUsedAt = session.LastUsedAt,
            ExpiresAt = session.ExpiresAt,
            Address = session.Address,
            UserAgent = session.UserAgent
        });
        await context.SaveChangesAsync(ct);
    }

    public async Task<PanelSession?> GetByTokenHashAsync(byte[] tokenHash, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var entity = await context.PanelSessions.AsNoTracking().FirstOrDefaultAsync(x => x.TokenHash == tokenHash, ct);
        return entity == null ? null : ToModel(entity);
    }

    public async Task<List<PanelSession>> GetByAccountAsync(Guid accountId, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var sessions = await context.PanelSessions.AsNoTracking().Where(x => x.AccountId == accountId).ToListAsync(ct);
        return sessions.Select(ToModel).OrderByDescending(session => session.LastUsedAt).ToList();
    }

    public async Task TouchAsync(Guid id, DateTimeOffset lastUsedAt, DateTimeOffset expiresAt,
        CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var entity = await context.PanelSessions.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entity == null)
            return;
        entity.LastUsedAt = lastUsedAt;
        entity.ExpiresAt = expiresAt;
        await context.SaveChangesAsync(ct);
    }

    public async Task<bool> DeleteAsync(Guid accountId, Guid id, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        return await context.PanelSessions.Where(x => x.Id == id && x.AccountId == accountId)
            .ExecuteDeleteAsync(ct) > 0;
    }

    public async Task DeleteByAccountAsync(Guid accountId, Guid? keep = null, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        await context.PanelSessions.Where(x => x.AccountId == accountId && x.Id != keep).ExecuteDeleteAsync(ct);
    }

    public async Task DeleteExpiredAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        await context.PanelSessions.Where(x => x.ExpiresAt <= now).ExecuteDeleteAsync(ct);
    }

    private static PanelSession ToModel(PanelSessionEntity entity) => new()
    {
        Id = entity.Id,
        AccountId = entity.AccountId,
        TokenHash = entity.TokenHash,
        CreatedAt = entity.CreatedAt,
        LastUsedAt = entity.LastUsedAt,
        ExpiresAt = entity.ExpiresAt,
        Address = entity.Address,
        UserAgent = entity.UserAgent
    };
}
