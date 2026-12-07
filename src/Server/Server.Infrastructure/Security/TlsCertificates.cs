using System.Collections.Concurrent;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Server.Application.Abstractions.Persistence;
using Server.Core.Models.Certificates;
using Server.Infrastructure.Options;

namespace Server.Infrastructure.Security;

/// <summary>What a certificate in use says about itself, for the panel.</summary>
public sealed record CertificateDescription(
    string Subject,
    string Issuer,
    IReadOnlyList<string> Names,
    DateTimeOffset NotBefore,
    DateTimeOffset NotAfter,
    string Fingerprint,
    bool IsSelfSigned);

/// <summary>The certificate an owner presents, and why it is not the chosen one when it is not.</summary>
/// <param name="IsFallback">The chosen certificate could not be loaded, so the default one is presented.</param>
public sealed record CertificateState(
    CertificateSettings Settings,
    CertificateDescription Certificate,
    bool IsFallback,
    string? LoadError);

/// <summary>
/// The certificates of the panel and of every coordinator. Listeners ask for one at every TLS handshake, so a change
/// applies to new connections at once. A coordinator that chose nothing presents the panel's certificate; the panel
/// that chose nothing, or whose choice cannot be loaded, presents <see cref="ServerCertificate"/>.
/// </summary>
public sealed partial class TlsCertificates : ITlsCertificateSelector
{
    private const string OwnersDirectory = "owners";
    private const string UploadedCertificateFile = "uploaded.crt";
    private const string UploadedKeyFile = "uploaded.key";
    private const string AcmeCertificateFile = "acme.crt";
    private const string AcmeKeyFile = "acme.key";
    private const string SubjectAlternativeNameOid = "2.5.29.17";

    private readonly ServerCertificate _default;
    private readonly ICertificateSettingsRepository _repository;
    private readonly ILogger<TlsCertificates> _logger;
    private readonly string _directory;

    private readonly ConcurrentDictionary<string, Loaded> _loaded = new();
    private readonly ConcurrentDictionary<string, string> _errors = new();
    private readonly SemaphoreSlim _changeLock = new(1, 1);

    private sealed record Loaded(CertificateSettings Settings, X509Certificate2 Certificate,
        SslStreamCertificateContext Context, DateTime FileTimeUtc);

    public TlsCertificates(ServerCertificate defaultCertificate, ICertificateSettingsRepository repository,
        IOptions<StorageOptions> storage, ILogger<TlsCertificates> logger)
    {
        _default = defaultCertificate;
        _repository = repository;
        _logger = logger;
        _directory = Path.GetFullPath(storage.Value.CertificatesDirectory);
    }

    public X509Certificate2 GetCertificate(string owner)
    {
        if (_loaded.TryGetValue(owner, out var loaded))
            return loaded.Certificate;
        if (owner != CertificateSettings.PanelOwner && _loaded.TryGetValue(CertificateSettings.PanelOwner, out var panel))
            return panel.Certificate;
        return _default.Certificate;
    }

    public SslStreamCertificateContext GetContext(string owner)
    {
        if (_loaded.TryGetValue(owner, out var loaded))
            return loaded.Context;
        if (owner != CertificateSettings.PanelOwner && _loaded.TryGetValue(CertificateSettings.PanelOwner, out var panel))
            return panel.Context;
        return _default.Context;
    }

    public string GetFingerprint(string owner) => ServerCertificate.Fingerprint(GetCertificate(owner));

    /// <summary>Owners are "panel" or coordinator ids; anything else could reach outside the certificates directory.</summary>
    public static bool IsValidOwner(string owner) => OwnerPattern().IsMatch(owner);

    [GeneratedRegex("^[A-Za-z0-9-]{1,64}$")]
    private static partial Regex OwnerPattern();

    /// <summary>Loads every stored choice; one that fails falls back and keeps its error for the panel.</summary>
    public async Task LoadAllAsync(CancellationToken ct = default)
    {
        foreach (var settings in await _repository.GetAllAsync(ct))
        {
            if (settings.Source == CertificateSource.Default || !IsValidOwner(settings.Owner))
                continue;
            if (TryLoad(settings, out var loaded, out var error))
            {
                Use(settings.Owner, loaded!);
                _logger.LogInformation("Certificate of {Owner}: {Subject} from {Source}, valid until {NotAfter:yyyy-MM-dd}.",
                    settings.Owner, loaded!.Certificate.Subject, settings.Source, loaded.Certificate.NotAfter);
            }
            else
            {
                _errors[settings.Owner] = error!;
                _logger.LogWarning("Certificate of {Owner} ({Source}) could not be loaded, the default one is used: {Error}",
                    settings.Owner, settings.Source, error);
            }
        }
    }

    public async Task<CertificateState> GetStateAsync(string owner, CancellationToken ct = default)
    {
        var settings = await _repository.GetAsync(owner, ct);
        var certificate = GetCertificate(owner);
        var isFallback = settings.Source != CertificateSource.Default && !_loaded.ContainsKey(owner);
        _errors.TryGetValue(owner, out var error);
        return new CertificateState(settings, Describe(certificate), isFallback, isFallback ? error : null);
    }

    /// <summary>
    /// Switches the owner to another source. The new certificate is loaded first: when it cannot be, nothing changes
    /// and the error is returned. An ACME choice without a certificate yet is saved and waits for its first issue.
    /// </summary>
    public async Task<string?> ChooseAsync(CertificateSettings settings, CancellationToken ct = default)
    {
        await _changeLock.WaitAsync(ct);
        try
        {
            var current = await _repository.GetAsync(settings.Owner, ct);
            // The ACME history stays with the owner
            settings = settings with
            {
                AcmeLastAttemptAt = current.AcmeLastAttemptAt,
                AcmeLastError = current.AcmeLastError
            };

            if (settings.Source == CertificateSource.Default)
            {
                await SaveAsync(settings, ct);
                Forget(settings.Owner);
                return null;
            }

            settings = settings.Source switch
            {
                CertificateSource.Uploaded => settings with
                {
                    CertificatePath = OwnerFile(settings.Owner, UploadedCertificateFile),
                    KeyPath = OwnerFile(settings.Owner, UploadedKeyFile)
                },
                CertificateSource.Acme => settings with
                {
                    CertificatePath = OwnerFile(settings.Owner, AcmeCertificateFile),
                    KeyPath = OwnerFile(settings.Owner, AcmeKeyFile)
                },
                _ => settings
            };

            if (TryLoad(settings, out var loaded, out var error))
            {
                await SaveAsync(settings, ct);
                Use(settings.Owner, loaded!);
                return null;
            }

            if (settings.Source != CertificateSource.Acme)
                return error;

            // Nothing issued yet: the owner keeps presenting what it did until the first certificate arrives
            await SaveAsync(settings, ct);
            return null;
        }
        finally
        {
            _changeLock.Release();
        }
    }

    /// <summary>Checks the pair, keeps it in the owner's directory and switches the owner to it.</summary>
    public async Task<string?> UploadAsync(string owner, string certificatePem, string keyPem,
        CancellationToken ct = default)
    {
        if (CheckPair(certificatePem, keyPem) is { } error)
            return error;

        await _changeLock.WaitAsync(ct);
        try
        {
            WritePair(owner, UploadedCertificateFile, UploadedKeyFile, certificatePem, keyPem);
        }
        finally
        {
            _changeLock.Release();
        }

        var current = await _repository.GetAsync(owner, ct);
        return await ChooseAsync(current with { Source = CertificateSource.Uploaded }, ct);
    }

    /// <summary>Keeps a certificate the ACME authority issued and presents it, when the owner still uses ACME.</summary>
    internal async Task StoreIssuedAsync(string owner, string certificatePem, string keyPem, DateTimeOffset attemptAt,
        CancellationToken ct = default)
    {
        await _changeLock.WaitAsync(ct);
        try
        {
            WritePair(owner, AcmeCertificateFile, AcmeKeyFile, certificatePem, keyPem);
            var settings = await _repository.GetAsync(owner, ct);
            if (settings.Source != CertificateSource.Acme)
                return;

            settings = settings with
            {
                CertificatePath = OwnerFile(owner, AcmeCertificateFile),
                KeyPath = OwnerFile(owner, AcmeKeyFile),
                AcmeLastAttemptAt = attemptAt,
                AcmeLastError = null
            };
            await _repository.SaveAsync(settings, ct);
            if (TryLoad(settings, out var loaded, out var error))
                Use(owner, loaded!);
            else
                _errors[owner] = error!;
        }
        finally
        {
            _changeLock.Release();
        }
    }

    internal async Task RecordAcmeFailureAsync(string owner, DateTimeOffset attemptAt, string error,
        CancellationToken ct = default)
    {
        await _changeLock.WaitAsync(ct);
        try
        {
            var settings = await _repository.GetAsync(owner, ct);
            await _repository.SaveAsync(settings with { AcmeLastAttemptAt = attemptAt, AcmeLastError = error }, ct);
        }
        finally
        {
            _changeLock.Release();
        }
    }

    /// <summary>The ACME certificate the owner presents now, null when there is none yet.</summary>
    internal X509Certificate2? GetIssued(string owner) =>
        _loaded.TryGetValue(owner, out var loaded) && loaded.Settings.Source == CertificateSource.Acme
            ? loaded.Certificate
            : null;

    /// <summary>
    /// Reloads certificates taken from files that changed on disk, as certbot or another tool renews them in place.
    /// </summary>
    public async Task ReloadChangedFilesAsync(CancellationToken ct = default)
    {
        foreach (var settings in await _repository.GetAllAsync(ct))
        {
            if (settings.Source != CertificateSource.Files || !IsValidOwner(settings.Owner))
                continue;

            var known = _loaded.TryGetValue(settings.Owner, out var loaded) ? loaded.FileTimeUtc : DateTime.MinValue;
            if (FileTime(settings) <= known)
                continue;

            if (TryLoad(settings, out var reloaded, out var error))
            {
                Use(settings.Owner, reloaded!);
                _logger.LogInformation("Certificate of {Owner} changed on disk and was reloaded, valid until {NotAfter:yyyy-MM-dd}.",
                    settings.Owner, reloaded!.Certificate.NotAfter);
            }
            else if (!_errors.TryGetValue(settings.Owner, out var last) || last != error)
            {
                _errors[settings.Owner] = error!;
                _logger.LogWarning("Certificate of {Owner} changed on disk but could not be loaded: {Error}",
                    settings.Owner, error);
            }
        }
    }

    public static CertificateDescription Describe(X509Certificate2 certificate)
    {
        var names = new List<string>();
        foreach (var extension in certificate.Extensions)
            if (extension.Oid?.Value == SubjectAlternativeNameOid)
            {
                var alternative = extension as X509SubjectAlternativeNameExtension
                                  ?? new X509SubjectAlternativeNameExtension(extension.RawData, extension.Critical);
                names.AddRange(alternative.EnumerateDnsNames());
                names.AddRange(alternative.EnumerateIPAddresses().Select(address => address.ToString()));
            }

        return new CertificateDescription(certificate.Subject, certificate.Issuer, names,
            new DateTimeOffset(certificate.NotBefore.ToUniversalTime()),
            new DateTimeOffset(certificate.NotAfter.ToUniversalTime()),
            ServerCertificate.Fingerprint(certificate),
            certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData));
    }

    /// <summary>Whether the certificate covers the host, wildcards included; an empty host is covered.</summary>
    public static bool Covers(CertificateDescription certificate, string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return true;
        host = host.Trim().TrimEnd('.');
        foreach (var name in certificate.Names)
        {
            if (string.Equals(name, host, StringComparison.OrdinalIgnoreCase))
                return true;
            if (name.StartsWith("*.", StringComparison.Ordinal)
                && host.IndexOf('.') is var dot and > 0
                && string.Equals(name[2..], host[(dot + 1)..], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    // Helpers

    private void Use(string owner, Loaded loaded)
    {
        _loaded[owner] = loaded;
        _errors.TryRemove(owner, out _);
    }

    private void Forget(string owner)
    {
        _errors.TryRemove(owner, out _);
        _loaded.TryRemove(owner, out _);
    }

    private async Task SaveAsync(CertificateSettings settings, CancellationToken ct)
    {
        if (settings.Source == CertificateSource.Default && settings.Domain == null)
            await _repository.DeleteAsync(settings.Owner, ct);
        else
            await _repository.SaveAsync(settings, ct);
    }

    // The old certificate is not disposed: a handshake running on another thread may still hold it
    private static bool TryLoad(CertificateSettings settings, out Loaded? loaded, out string? error)
    {
        loaded = null;
        if (string.IsNullOrWhiteSpace(settings.CertificatePath) || string.IsNullOrWhiteSpace(settings.KeyPath))
        {
            error = "No certificate file and key file are set.";
            return false;
        }

        try
        {
            var certificate = ServerCertificate.LoadPem(settings.CertificatePath, settings.KeyPath);
            if (!certificate.HasPrivateKey)
            {
                error = "The key does not belong to the certificate.";
                return false;
            }

            var context = ServerCertificate.CreateContext(certificate, settings.CertificatePath);
            loaded = new Loaded(settings, certificate, context, FileTime(settings));
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or CryptographicException or ArgumentException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static DateTime FileTime(CertificateSettings settings)
    {
        try
        {
            var certificate = File.GetLastWriteTimeUtc(settings.CertificatePath!);
            var key = File.GetLastWriteTimeUtc(settings.KeyPath!);
            return certificate > key ? certificate : key;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return DateTime.MinValue;
        }
    }

    /// <summary>Null when the PEM certificate and key form a pair, else what is wrong.</summary>
    public static string? CheckPair(string certificatePem, string keyPem)
    {
        try
        {
            using var certificate = X509Certificate2.CreateFromPem(certificatePem, keyPem);
            return certificate.HasPrivateKey ? null : "The key does not belong to the certificate.";
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return $"Not a PEM certificate with its key: {ex.Message}";
        }
    }

    private string OwnerFile(string owner, string file) => Path.Combine(_directory, OwnersDirectory, owner, file);

    private void WritePair(string owner, string certificateFile, string keyFile, string certificatePem, string keyPem)
    {
        var directory = Path.Combine(_directory, OwnersDirectory, owner);
        Directory.CreateDirectory(directory);
        WriteFile(Path.Combine(directory, keyFile), keyPem, isSecret: true);
        WriteFile(Path.Combine(directory, certificateFile), certificatePem, isSecret: false);
    }

    // Written next to the target and moved over it, so a reader never sees half a file
    private static void WriteFile(string path, string content, bool isSecret)
    {
        var temporary = path + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (isSecret && !OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        using (var writer = new StreamWriter(temporary, options))
            writer.Write(content);
        File.Move(temporary, path, overwrite: true);
    }
}
