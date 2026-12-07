using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Server.Application.Logging;
using Server.Application.Abstractions.Persistence;
using Server.Application.Orchestrator.Settings;
using Server.Asp.Web.Api.Contracts;
using Server.Asp.Web.Auth;
using Server.Core.Models.Certificates;
using Server.Infrastructure.Security;
using Server.Infrastructure.Security.Acme;

namespace Server.Asp.Web.Api;

/// <summary>
/// TLS certificates of the control panel ("panel") and of each coordinator (its id), and the Let's Encrypt account.
/// A new certificate applies to new connections at once, without a restart.
/// </summary>
[ApiController]
[Authorize]
[Route(PanelRoutes.Api + "/certificates")]
[Produces("application/json")]
public class CertificatesController(
    TlsCertificates certificates,
    AcmeService acme,
    ICertificateSettingsRepository repository,
    ICoordinatorSettingsService coordinators,
    ILogger<CertificatesController> logger) : ControllerBase
{
    private const long MaxPemBytes = 64 * 1024;

    [HttpGet("acme")]
    public async Task<AcmeSettingsDto> GetAcme(CancellationToken ct)
    {
        var settings = await repository.GetAcmeAsync(ct);
        return new AcmeSettingsDto(settings.Email, settings.UseStaging, settings.ChallengePort, settings.TermsAccepted);
    }

    [HttpPut("acme")]
    [ProducesResponseType<AcmeSettingsDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<AcmeSettingsDto>> SetAcme(AcmeSettingsDto request, CancellationToken ct)
    {
        var email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();
        if (email != null && (!email.Contains('@') || email.Any(char.IsWhiteSpace) || email.Any(char.IsControl)))
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: $"'{email}' is not an e-mail address.");

        var settings = new AcmeSettings(email, request.UseStaging, request.ChallengePort, request.TermsAccepted);
        await repository.SaveAcmeAsync(settings, ct);
        logger.LogInformation("ACME settings changed by {Actor}: {Authority}, challenge port {Port}.",
            HttpContext.PanelIdentity().Account.Username, settings.UseStaging ? "staging" : "production",
            settings.ChallengePort);
        return new AcmeSettingsDto(settings.Email, settings.UseStaging, settings.ChallengePort, settings.TermsAccepted);
    }

    /// <summary>The terms of service of Let's Encrypt, read from the authority.</summary>
    [HttpGet("acme/terms")]
    public async Task<AcmeTermsDto> GetTerms([FromQuery] bool staging, CancellationToken ct) =>
        new((await acme.GetTermsOfServiceAsync(staging, ct))?.ToString());

    [HttpGet("{owner}")]
    [ProducesResponseType<CertificateStateDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CertificateStateDto>> Get(string owner, CancellationToken ct)
    {
        if (!await ExistsAsync(owner, ct))
            return NotFound();
        return await StateAsync(owner, ct);
    }

    /// <summary>
    /// Switches to another source. The certificate is loaded before anything is saved, so a choice that cannot be
    /// loaded changes nothing. Let's Encrypt without a certificate yet is saved, and issues when asked to.
    /// </summary>
    [HttpPut("{owner}")]
    [ProducesResponseType<CertificateStateDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CertificateStateDto>> Choose(string owner, ChooseCertificateDto request,
        CancellationToken ct)
    {
        if (!await ExistsAsync(owner, ct))
            return NotFound();

        var current = await repository.GetAsync(owner, ct);
        var domain = current.Domain;
        if (owner == CertificateSettings.PanelOwner)
        {
            domain = string.IsNullOrWhiteSpace(request.Domain) ? null : request.Domain.Trim().ToLowerInvariant();
            if (domain != null && !CoordinatorSettingsValidator.IsPublicHost(domain))
                return Problem(statusCode: StatusCodes.Status400BadRequest,
                    title: $"'{domain}' is not an IP address or a domain (no scheme or port).");
        }

        var settings = new CertificateSettings(owner, request.Source, Domain: domain);
        if (request.Source == CertificateSource.Files)
        {
            if (string.IsNullOrWhiteSpace(request.CertificatePath) || string.IsNullOrWhiteSpace(request.KeyPath))
                return Problem(statusCode: StatusCodes.Status400BadRequest,
                    title: "Give the paths of both the certificate and its key.");
            settings = settings with
            {
                CertificatePath = request.CertificatePath.Trim(),
                KeyPath = request.KeyPath.Trim()
            };
        }

        if (await certificates.ChooseAsync(settings, ct) is { } error)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: error);

        logger.LogInformation("Certificate of {Owner} set to {Source} by {Actor}.", LogSafe.Value(owner), request.Source,
            HttpContext.PanelIdentity().Account.Username);
        return await StateAsync(owner, ct);
    }

    /// <summary>A PEM certificate (with its chain) and its PEM key; checked, kept on the server and used at once.</summary>
    [HttpPost("{owner}/upload")]
    [RequestSizeLimit(2 * MaxPemBytes + 16 * 1024)]
    [ProducesResponseType<CertificateStateDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CertificateStateDto>> Upload(string owner, IFormFile certificate, IFormFile key,
        CancellationToken ct)
    {
        if (!await ExistsAsync(owner, ct))
            return NotFound();
        if (certificate.Length is 0 or > MaxPemBytes || key.Length is 0 or > MaxPemBytes)
            return Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "The certificate and the key must be PEM files of at most 64 KB.");

        var certificatePem = await ReadAsync(certificate, ct);
        var keyPem = await ReadAsync(key, ct);
        if (await certificates.UploadAsync(owner, certificatePem, keyPem, ct) is { } error)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: error);

        logger.LogInformation("Certificate of {Owner} uploaded by {Actor}.", LogSafe.Value(owner),
            HttpContext.PanelIdentity().Account.Username);
        return await StateAsync(owner, ct);
    }

    /// <summary>Asks Let's Encrypt for a certificate now; takes up to a minute or two.</summary>
    [HttpPost("{owner}/issue")]
    [ProducesResponseType<CertificateStateDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CertificateStateDto>> Issue(string owner, CancellationToken ct)
    {
        if (!await ExistsAsync(owner, ct))
            return NotFound();

        // Not cut short when the browser leaves: a half-done order is only wasted
        var result = await acme.IssueAsync(owner, CancellationToken.None);
        return result.IsIssued
            ? await StateAsync(owner, ct)
            : Problem(statusCode: StatusCodes.Status400BadRequest, title: result.Error);
    }

    // Helpers

    private async Task<bool> ExistsAsync(string owner, CancellationToken ct) =>
        TlsCertificates.IsValidOwner(owner)
        && (owner == CertificateSettings.PanelOwner || await coordinators.GetAsync(owner, ct) != null);

    private async Task<CertificateStateDto> StateAsync(string owner, CancellationToken ct)
    {
        var state = await certificates.GetStateAsync(owner, ct);
        var settings = state.Settings;
        var domain = await acme.GetDomainAsync(owner, ct);
        var info = state.Certificate;

        string? inherited = null;
        if (settings.Source == CertificateSource.Default || state.IsFallback)
            inherited = owner != CertificateSettings.PanelOwner
                        && (await repository.GetAsync(CertificateSettings.PanelOwner, ct)).Source != CertificateSource.Default
                ? CertificateSettings.PanelOwner
                : "server";

        DateTimeOffset? renewsAt = settings.Source == CertificateSource.Acme && !state.IsFallback
            ? info.NotAfter - AcmeService.RenewBefore
            : null;

        return new CertificateStateDto(
            owner,
            settings.Source,
            settings.Source == CertificateSource.Files ? settings.CertificatePath : null,
            settings.Source == CertificateSource.Files ? settings.KeyPath : null,
            domain,
            new CertificateInfoDto(info.Subject, info.Issuer, info.Names, info.NotBefore, info.NotAfter,
                info.Fingerprint, info.IsSelfSigned),
            inherited,
            TlsCertificates.Covers(info, domain),
            state.IsFallback,
            state.LoadError,
            new AcmeStateDto(settings.AcmeLastAttemptAt, settings.AcmeLastError, renewsAt,
                acme.IssuingOwner == owner));
    }

    private static async Task<string> ReadAsync(IFormFile file, CancellationToken ct)
    {
        using var reader = new StreamReader(file.OpenReadStream());
        return await reader.ReadToEndAsync(ct);
    }
}
