using Server.Core.Models.Certificates;

namespace Server.Application.Abstractions.Persistence;

/// <summary>Certificate choices of the panel and the coordinators, and the ACME account.</summary>
public interface ICertificateSettingsRepository
{
    Task<IReadOnlyList<CertificateSettings>> GetAllAsync(CancellationToken ct = default);
    /// <summary>The stored settings, or <see cref="CertificateSettings.Default"/> when there are none.</summary>
    Task<CertificateSettings> GetAsync(string owner, CancellationToken ct = default);
    Task SaveAsync(CertificateSettings settings, CancellationToken ct = default);
    Task DeleteAsync(string owner, CancellationToken ct = default);

    Task<AcmeSettings> GetAcmeAsync(CancellationToken ct = default);
    Task SaveAcmeAsync(AcmeSettings settings, CancellationToken ct = default);
}
