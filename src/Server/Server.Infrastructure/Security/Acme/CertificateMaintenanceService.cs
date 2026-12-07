using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Server.Application.Abstractions.Persistence;

namespace Server.Infrastructure.Security.Acme;

/// <summary>
/// Loads the chosen certificates at start, then every hour reloads certificate files changed on disk and renews
/// ACME certificates close to their end.
/// </summary>
public sealed class CertificateMaintenanceService(
    TlsCertificates certificates,
    AcmeService acme,
    ICertificateSettingsRepository repository,
    ILogger<CertificateMaintenanceService> logger) : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromMinutes(1);

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await certificates.LoadAllAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Chosen certificates could not be read; the default certificate is used everywhere.");
        }

        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstCheckDelay, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await CheckAsync(stoppingToken);
                await Task.Delay(CheckInterval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task CheckAsync(CancellationToken ct)
    {
        try
        {
            await certificates.ReloadChangedFilesAsync(ct);
            foreach (var settings in await repository.GetAllAsync(ct))
                if (TlsCertificates.IsValidOwner(settings.Owner) && await acme.IsDueAsync(settings, ct))
                    await acme.IssueAsync(settings.Owner, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Checking the certificates failed.");
        }
    }
}
