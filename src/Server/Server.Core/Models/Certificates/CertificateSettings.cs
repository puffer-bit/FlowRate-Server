namespace Server.Core.Models.Certificates;

/// <summary>Where the TLS certificate of the control panel or of a coordinator comes from.</summary>
public enum CertificateSource
{
    /// <summary>
    /// The panel: Certificate:Path and Certificate:KeyPath of the configuration, else a generated self-signed one.
    /// A coordinator: the certificate of the panel.
    /// </summary>
    Default = 0,

    /// <summary>PEM files on the server, named by their paths.</summary>
    Files = 1,

    /// <summary>PEM files uploaded through the control panel and kept in the certificates directory.</summary>
    Uploaded = 2,

    /// <summary>Issued and renewed by an ACME authority (Let's Encrypt) for the domain of the owner.</summary>
    Acme = 3
}

/// <summary>
/// The certificate choice of one owner: the control panel (<see cref="PanelOwner"/>) or a coordinator (its id).
/// An owner without stored settings uses <see cref="CertificateSource.Default"/>.
/// </summary>
/// <param name="Domain">
/// The panel only: the domain it is reached by, which an ACME certificate is issued for. A coordinator takes its
/// public host instead.
/// </param>
/// <param name="AcmeLastAttemptAt">When a certificate was last requested from the ACME authority.</param>
/// <param name="AcmeLastError">Why the last request failed; null after a success.</param>
public sealed record CertificateSettings(
    string Owner,
    CertificateSource Source,
    string? CertificatePath = null,
    string? KeyPath = null,
    string? Domain = null,
    DateTimeOffset? AcmeLastAttemptAt = null,
    string? AcmeLastError = null)
{
    public const string PanelOwner = "panel";

    public bool IsPanel => Owner == PanelOwner;

    public static CertificateSettings Default(string owner) => new(owner, CertificateSource.Default);
}

/// <summary>The ACME account certificates are issued under, shared by the panel and every coordinator.</summary>
/// <param name="Email">Where the authority sends expiry warnings; optional.</param>
/// <param name="UseStaging">Let's Encrypt staging: untrusted certificates with high limits, for trying it out.</param>
/// <param name="ChallengePort">
/// The port HTTP-01 challenges are answered on. The authority always asks on port 80, so another port only works
/// behind a forward from 80; 0 turns the listener off.
/// </param>
/// <param name="TermsAccepted">The terms of service of the authority were accepted in the panel.</param>
public sealed record AcmeSettings(
    string? Email = null,
    bool UseStaging = false,
    int ChallengePort = AcmeSettings.DefaultChallengePort,
    bool TermsAccepted = false)
{
    public const int DefaultChallengePort = 80;

    public static AcmeSettings Defaults { get; } = new();
}
