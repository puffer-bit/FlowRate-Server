using Server.Core.Models.Panel;

namespace Server.Application.Abstractions.Persistence;

public interface IPanelAccountRepository
{
    Task<int> CountAsync(CancellationToken ct = default);
    Task<List<PanelAccount>> GetAllAsync(CancellationToken ct = default);
    Task<PanelAccount?> GetAsync(Guid id, CancellationToken ct = default);
    Task<PanelAccount?> GetByUsernameAsync(string username, CancellationToken ct = default);
    /// <summary>False when the username is taken.</summary>
    Task<bool> AddAsync(PanelAccount account, CancellationToken ct = default);
    Task UpdateAsync(PanelAccount account, CancellationToken ct = default);
    /// <summary>Removes the account with its sessions.</summary>
    Task<bool> DeleteAsync(Guid id, CancellationToken ct = default);
    /// <summary>Removes every account and session: the panel goes back to its first setup.</summary>
    Task DeleteAllAsync(CancellationToken ct = default);
}

public interface IPanelSessionRepository
{
    Task AddAsync(PanelSession session, CancellationToken ct = default);
    Task<PanelSession?> GetByTokenHashAsync(byte[] tokenHash, CancellationToken ct = default);
    Task<List<PanelSession>> GetByAccountAsync(Guid accountId, CancellationToken ct = default);
    Task TouchAsync(Guid id, DateTimeOffset lastUsedAt, DateTimeOffset expiresAt, CancellationToken ct = default);
    /// <summary>False when the account has no such session.</summary>
    Task<bool> DeleteAsync(Guid accountId, Guid id, CancellationToken ct = default);
    /// <summary>Ends every session of the account but <paramref name="keep"/>.</summary>
    Task DeleteByAccountAsync(Guid accountId, Guid? keep = null, CancellationToken ct = default);
    Task DeleteExpiredAsync(DateTimeOffset now, CancellationToken ct = default);
}
