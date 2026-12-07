using System.Collections.Concurrent;
using System.Net;
using Certes;
using Certes.Acme;
using Certes.Acme.Resource;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Server.Application.Logging;
using Microsoft.Extensions.Options;
using Server.Application.Abstractions.Persistence;
using Server.Application.Orchestrator.Settings;
using Server.Core.Models.Certificates;
using Server.Infrastructure.Options;

namespace Server.Infrastructure.Security.Acme;

/// <summary>The outcome of asking the ACME authority for a certificate.</summary>
public sealed record AcmeIssueResult(bool IsIssued, string? Error)
{
    public static AcmeIssueResult Issued { get; } = new(true, null);
    public static AcmeIssueResult Fail(string error) => new(false, error);
}

/// <summary>
/// Gets certificates from an ACME authority (Let's Encrypt) with HTTP-01 challenges, for the panel and the
/// coordinators. The challenge listener is up only while a certificate is being issued. One issue runs at a time.
/// </summary>
public sealed class AcmeService
{
    /// <summary>A certificate this close to its end is renewed.</summary>
    public static readonly TimeSpan RenewBefore = TimeSpan.FromDays(30);

    /// <summary>After a failure, the next automatic attempt waits this long.</summary>
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(6);

    private static readonly TimeSpan ValidationTimeout = TimeSpan.FromSeconds(90);
    private const string AccountDirectory = "acme";

    private readonly ICertificateSettingsRepository _repository;
    private readonly ICoordinatorSettingsStore _coordinators;
    private readonly TlsCertificates _certificates;
    private readonly TimeProvider _time;
    private readonly ILogger<AcmeService> _logger;
    private readonly string _directory;

    private readonly SemaphoreSlim _issueLock = new(1, 1);
    private readonly ConcurrentDictionary<string, string> _challenges = new();

    public AcmeService(ICertificateSettingsRepository repository, ICoordinatorSettingsStore coordinators,
        TlsCertificates certificates, IOptions<StorageOptions> storage, TimeProvider time, ILogger<AcmeService> logger)
    {
        _repository = repository;
        _coordinators = coordinators;
        _certificates = certificates;
        _time = time;
        _logger = logger;
        _directory = Path.Combine(Path.GetFullPath(storage.Value.CertificatesDirectory), AccountDirectory);
    }

    /// <summary>An owner is being issued a certificate now.</summary>
    public string? IssuingOwner { get; private set; }

    public static Uri Directory(bool staging) =>
        staging ? WellKnownServers.LetsEncryptStagingV2 : WellKnownServers.LetsEncryptV2;

    /// <summary>The terms of service of the authority, for the panel to link before they are accepted.</summary>
    public async Task<Uri?> GetTermsOfServiceAsync(bool staging, CancellationToken ct = default)
    {
        try
        {
            return await new AcmeContext(Directory(staging)).TermsOfService().WaitAsync(ct);
        }
        catch (Exception ex) when (ex is AcmeException or HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning("Could not read the terms of service of the ACME authority: {Error}", ex.Message);
            return null;
        }
    }

    /// <summary>The domain a certificate is issued for: the panel's own, or the public host of the coordinator.</summary>
    public async Task<string?> GetDomainAsync(string owner, CancellationToken ct = default)
    {
        if (owner == CertificateSettings.PanelOwner)
            return (await _repository.GetAsync(owner, ct)).Domain;
        return (await _coordinators.GetAsync(owner, ct))?.PublicHost;
    }

    /// <summary>Why no certificate can be asked for the domain, null when one can.</summary>
    public static string? CheckDomain(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain))
            return "Set the domain first.";
        if (IPAddress.TryParse(domain, out _))
            return "Certificates are issued for domains, not for IP addresses.";
        if (Uri.CheckHostName(domain) != UriHostNameType.Dns || !domain.Contains('.'))
            return $"'{domain}' is not a public domain.";
        if (domain.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || domain.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || domain.EndsWith(".lan", StringComparison.OrdinalIgnoreCase))
            return $"'{domain}' is not reachable from the internet.";
        return null;
    }

    /// <summary>
    /// Whether the owner's certificate needs a new issue: none yet, another domain, or close to its end. A recent
    /// failure waits <see cref="RetryAfterFailure"/>.
    /// </summary>
    public async Task<bool> IsDueAsync(CertificateSettings settings, CancellationToken ct = default)
    {
        if (settings.Source != CertificateSource.Acme)
            return false;

        var now = _time.GetUtcNow();
        if (settings.AcmeLastError != null && settings.AcmeLastAttemptAt is { } last && now - last < RetryAfterFailure)
            return false;

        var domain = await GetDomainAsync(settings.Owner, ct);
        if (CheckDomain(domain) != null)
            return false;

        if (_certificates.GetIssued(settings.Owner) is not { } issued)
            return true;
        var description = TlsCertificates.Describe(issued);
        return !TlsCertificates.Covers(description, domain) || description.NotAfter - now < RenewBefore;
    }

    /// <summary>Asks for a certificate for the owner's domain and presents it once issued.</summary>
    public async Task<AcmeIssueResult> IssueAsync(string owner, CancellationToken ct = default)
    {
        var settings = await _repository.GetAsync(owner, ct);
        if (settings.Source != CertificateSource.Acme)
            return AcmeIssueResult.Fail("Choose Let's Encrypt as the source of the certificate first.");

        var account = await _repository.GetAcmeAsync(ct);
        if (!account.TermsAccepted)
            return AcmeIssueResult.Fail("Accept the terms of service of Let's Encrypt in the ACME settings first.");
        if (account.ChallengePort == 0)
            return AcmeIssueResult.Fail("The challenge port is off; set one in the ACME settings.");

        var domain = (await GetDomainAsync(owner, ct))?.Trim().ToLowerInvariant();
        if (CheckDomain(domain) is { } domainError)
            return AcmeIssueResult.Fail(domainError);

        if (!await _issueLock.WaitAsync(TimeSpan.Zero, ct))
            return AcmeIssueResult.Fail("Another certificate is being issued; try again in a minute.");

        var attemptAt = _time.GetUtcNow();
        IssuingOwner = owner;
        try
        {
            _logger.LogInformation("Asking {Authority} for a certificate for {Domain} ({Owner}).",
                account.UseStaging ? "Let's Encrypt staging" : "Let's Encrypt", LogSafe.Value(domain), LogSafe.Value(owner));

            var (certificatePem, keyPem) = await RequestAsync(domain!, account, ct);
            await _certificates.StoreIssuedAsync(owner, certificatePem, keyPem, attemptAt, ct);
            _logger.LogInformation("Certificate for {Domain} ({Owner}) issued.", LogSafe.Value(domain), LogSafe.Value(owner));
            return AcmeIssueResult.Issued;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var error = Explain(ex);
            _logger.LogWarning("Certificate for {Domain} ({Owner}) was not issued: {Error}", LogSafe.Value(domain),
                LogSafe.Value(owner), LogSafe.Value(error));
            await _certificates.RecordAcmeFailureAsync(owner, attemptAt, error, CancellationToken.None);
            return AcmeIssueResult.Fail(error);
        }
        finally
        {
            IssuingOwner = null;
            _issueLock.Release();
        }
    }

    private async Task<(string Certificate, string Key)> RequestAsync(string domain, AcmeSettings account,
        CancellationToken ct)
    {
        var acme = new AcmeContext(Directory(account.UseStaging), LoadOrCreateAccountKey(account.UseStaging));
        IList<string> contact = string.IsNullOrWhiteSpace(account.Email) ? [] : [$"mailto:{account.Email.Trim()}"];
        // An account that exists for the key is returned as it is
        await acme.NewAccount(contact, termsOfServiceAgreed: true);

        var order = await acme.NewOrder([domain]);
        var authorization = (await order.Authorizations()).Single();
        var challenge = await authorization.Http();

        var listener = await StartChallengeListenerAsync(account.ChallengePort);
        _challenges[challenge.Token] = challenge.KeyAuthz;
        try
        {
            await challenge.Validate();
            await WaitForValidationAsync(authorization, domain, ct);
        }
        finally
        {
            _challenges.TryRemove(challenge.Token, out _);
            await listener.StopAsync(CancellationToken.None);
            await listener.DisposeAsync();
        }

        var key = KeyFactory.NewKey(KeyAlgorithm.ES256);
        var chain = await order.Generate(new CsrInfo { CommonName = domain }, key);
        return (chain.ToPem(), key.ToPem());
    }

    private static async Task WaitForValidationAsync(IAuthorizationContext authorization, string domain,
        CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ValidationTimeout);
        while (true)
        {
            var resource = await authorization.Resource();
            switch (resource.Status)
            {
                case AuthorizationStatus.Valid:
                    return;
                case AuthorizationStatus.Pending:
                    await Task.Delay(TimeSpan.FromSeconds(2), timeout.Token);
                    continue;
                default:
                    var detail = resource.Challenges?
                        .Select(challenge => challenge.Error?.Detail)
                        .FirstOrDefault(text => !string.IsNullOrEmpty(text));
                    throw new InvalidOperationException(detail != null
                        ? $"{domain} did not pass the check: {detail}"
                        : $"{domain} did not pass the check ({resource.Status}).");
            }
        }
    }

    private IKey LoadOrCreateAccountKey(bool staging)
    {
        var path = Path.Combine(_directory, staging ? "account-staging.key" : "account.key");
        if (File.Exists(path))
            return KeyFactory.FromPem(File.ReadAllText(path));

        System.IO.Directory.CreateDirectory(_directory);
        var key = KeyFactory.NewKey(KeyAlgorithm.ES256);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var writer = new StreamWriter(path, options))
            writer.Write(key.ToPem());
        return key;
    }

    /// <summary>Plain HTTP on the challenge port, answering only the tokens being validated.</summary>
    private async Task<WebApplication> StartChallengeListenerAsync(int port)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Services.AddRouting();
        builder.WebHost.UseKestrelCore();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.ListenAnyIP(port);
        });

        var app = builder.Build();
        app.MapGet("/.well-known/acme-challenge/{token}", (string token) =>
            _challenges.TryGetValue(token, out var answer)
                ? Results.Text(answer, "application/octet-stream")
                : Results.NotFound());
        app.MapFallback(() => Results.NotFound());

        try
        {
            await app.StartAsync();
        }
        catch (Exception ex)
        {
            await app.DisposeAsync();
            throw new InvalidOperationException(
                $"Could not listen on port {port} for the check of Let's Encrypt: {ex.GetBaseException().Message}. " +
                "Port 80 needs root or the cap_net_bind_service capability, and nothing else may hold it.", ex);
        }

        _logger.LogInformation("Answering ACME challenges on port {Port}.", port);
        return app;
    }

    private static string Explain(Exception ex) => ex switch
    {
        AcmeRequestException request when request.Error?.Detail is { Length: > 0 } detail => detail,
        _ => ex.GetBaseException().Message
    };
}
