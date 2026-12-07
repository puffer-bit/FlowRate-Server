using System.ComponentModel.DataAnnotations;
using Server.Core.Models.Certificates;

namespace Server.Asp.Web.Api.Contracts;

/// <summary>A certificate as it describes itself.</summary>
/// <param name="Names">The DNS names and IP addresses it is valid for.</param>
/// <param name="Fingerprint">SHA-256 in hex; clients that do not trust the issuer pin it.</param>
public sealed record CertificateInfoDto(
    string Subject,
    string Issuer,
    IReadOnlyList<string> Names,
    DateTimeOffset NotBefore,
    DateTimeOffset NotAfter,
    string Fingerprint,
    bool IsSelfSigned);

/// <summary>The state of Let's Encrypt for one owner.</summary>
/// <param name="RenewsAt">When the certificate is renewed by itself; null while there is none.</param>
/// <param name="IsIssuing">A certificate is being asked for right now.</param>
public sealed record AcmeStateDto(
    DateTimeOffset? LastAttemptAt,
    string? LastError,
    DateTimeOffset? RenewsAt,
    bool IsIssuing);

/// <summary>The certificate choice of the panel ("panel") or of a coordinator, and the certificate presented.</summary>
/// <param name="Domain">
/// The domain the owner is reached by: the panel's own, or the public host of the coordinator. ACME issues for it and
/// <see cref="CoversDomain"/> checks it.
/// </param>
/// <param name="Inherited">
/// For <see cref="CertificateSource.Default"/>: "panel" when a coordinator presents the panel's certificate,
/// "server" for the certificate of the configuration or the generated one.
/// </param>
/// <param name="IsFallback">The chosen certificate could not be loaded; the default one is presented.</param>
public sealed record CertificateStateDto(
    string Owner,
    CertificateSource Source,
    string? CertificatePath,
    string? KeyPath,
    string? Domain,
    CertificateInfoDto Certificate,
    string? Inherited,
    bool CoversDomain,
    bool IsFallback,
    string? LoadError,
    AcmeStateDto Acme);

/// <summary>Another source for the certificate; uploading files is a separate request.</summary>
public sealed class ChooseCertificateDto
{
    public CertificateSource Source { get; init; }

    /// <summary>For <see cref="CertificateSource.Files"/>: the PEM certificate (with its chain) on the server.</summary>
    [StringLength(1024)]
    public string? CertificatePath { get; init; }

    /// <summary>For <see cref="CertificateSource.Files"/>: its PEM private key on the server.</summary>
    [StringLength(1024)]
    public string? KeyPath { get; init; }

    /// <summary>The panel only: the domain it is reached by. Coordinators set their public host in their settings.</summary>
    [StringLength(253)]
    public string? Domain { get; init; }
}

/// <summary>The ACME account certificates are issued under.</summary>
/// <param name="ChallengePort">Where HTTP-01 checks are answered; the authority asks on port 80. 0 turns it off.</param>
public sealed record AcmeSettingsDto(
    [property: StringLength(254)] string? Email,
    bool UseStaging,
    [property: Range(0, 65535)] int ChallengePort,
    bool TermsAccepted);

/// <param name="Url">The terms of service of the authority; null when it could not be reached.</param>
public sealed record AcmeTermsDto(string? Url);
