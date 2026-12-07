using System.ComponentModel.DataAnnotations;
using Server.Core.Models.Certificates;

namespace Server.Database.Entities;

/// <summary>The certificate choice of the panel ("panel") or of a coordinator (its id).</summary>
public class CertificateSettingsEntity
{
    [MaxLength(64)]
    public required string Owner { get; set; }

    public CertificateSource Source { get; set; }

    [MaxLength(1024)]
    public string? CertificatePath { get; set; }

    [MaxLength(1024)]
    public string? KeyPath { get; set; }

    /// <summary>The panel's domain, for ACME; coordinators use their public host.</summary>
    [MaxLength(253)]
    public string? Domain { get; set; }

    public DateTimeOffset? AcmeLastAttemptAt { get; set; }

    [MaxLength(1024)]
    public string? AcmeLastError { get; set; }
}

/// <summary>The ACME account, one row. Its key is a file in the certificates directory, not here.</summary>
public class AcmeSettingsEntity
{
    public int Id { get; set; } = 1;

    [MaxLength(254)]
    public string? Email { get; set; }

    public bool UseStaging { get; set; }

    public int ChallengePort { get; set; } = AcmeSettings.DefaultChallengePort;

    public bool TermsAccepted { get; set; }
}
