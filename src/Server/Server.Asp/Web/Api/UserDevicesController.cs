using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Server.Application.Abstractions.Persistence;
using Server.Application.Options;
using Server.Application.Orchestrator;
using Server.Application.Orchestrator.Control;
using Server.Asp.Web.Api.Contracts;
using Server.Infrastructure.Security;
using Shared.Enums.Auth;

namespace Server.Asp.Web.Api;

/// <summary>
/// The devices of a coordinator user, for the browser control panel: removing one that was lost, and giving out a
/// one-time login code that adds a new device when the user has nothing else left to log in with. Both go through the
/// running coordinator; a stopped one only lists the devices.
/// </summary>
[Authorize]
[ApiController]
[Route(PanelRoutes.Coordinator + "/users/{userId:int}")]
[Produces("application/json")]
public class UserDevicesController(
    IOrchestratorInstance orchestrator,
    ICoordinatorControl control,
    IUserRepository users,
    IUserSessionRepository devices,
    TlsCertificates certificates,
    Server.Application.Orchestrator.Settings.ICoordinatorSettingsService coordinatorSettings,
    IOptions<OrchestratorOptions> options,
    Server.Infrastructure.Coordinator.WebClient.WebClientFiles webClient,
    TimeProvider timeProvider) : ControllerBase
{
    [HttpGet("devices")]
    public async Task<ActionResult<List<UserDeviceDto>>> GetDevices(string id, int userId, CancellationToken ct)
    {
        if (!await IsUserAsync(id, userId, ct))
            return NotFound();

        var online = await control.GetOnlineDevicesAsync(id, userId);
        var list = await devices.GetByUserAsync(id, userId, timeProvider.GetUtcNow(), ct);
        return list.Select(device => new UserDeviceDto(device.Id, device.DeviceName, device.DevicePlatform,
                device.AppVersion, device.CreatedAt, device.LastUsedAt, device.ExpiresAt, device.LastAddress,
                device.IsTemporary, device.AddedBy, online.Contains(device.Id)))
            .ToList();
    }

    /// <summary>Removes the device; a connected one is disconnected and has to be added again.</summary>
    [HttpDelete("devices/{deviceId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RevokeDevice(string id, int userId, Guid deviceId, CancellationToken ct)
    {
        if (!await IsUserAsync(id, userId, ct))
            return NotFound();

        return await control.RemoveDeviceAsync(id, userId, deviceId) switch
        {
            null => NotRunning(),
            true => NoContent(),
            false => NotFound()
        };
    }

    /// <summary>
    /// A new one-time login code for the user, shown once: good for one device and 15 minutes. Codes given before and
    /// still unused stop working.
    /// </summary>
    [HttpPost("login-code")]
    [ProducesResponseType<LoginCodeDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<LoginCodeDto>> CreateLoginCode(string id, int userId, CancellationToken ct)
    {
        if (!await IsUserAsync(id, userId, ct))
            return NotFound();

        if (await control.IssueLoginCodeAsync(id, userId) is not { } issued)
            return NotRunning();
        var coordinator = orchestrator.GetCoordinatorSnapshot(id);
        var settings = await coordinatorSettings.GetAsync(id, ct);
        return new LoginCodeDto(issued.Code, issued.ExpiresAt, coordinator?.Port, certificates.GetFingerprint(id),
            PublicHost(settings?.PublicHost, coordinator?.Ip),
            settings is { IsWebClientEnabled: true } && webClient.IsInstalled);
    }

    /// <summary>
    /// The address for the login link: the public host of the coordinator, else the configured one, else its listen
    /// address when that is a specific one. Loopback and wildcard addresses lead nowhere on another device, so they
    /// give null.
    /// </summary>
    private string? PublicHost(string? coordinatorHost, string? coordinatorIp)
    {
        if (coordinatorHost is { Length: > 0 } && !IsLocalOnly(coordinatorHost))
            return coordinatorHost;
        var configured = options.Value.PublicHost.Trim();
        if (configured.Length > 0 && !IsLocalOnly(configured))
            return configured;
        return coordinatorIp is { Length: > 0 } && !IsLocalOnly(coordinatorIp) ? coordinatorIp : null;
    }

    private static bool IsLocalOnly(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(host, out var address)
            && (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)));

    private ObjectResult NotRunning() => Problem(statusCode: StatusCodes.Status409Conflict,
        title: "Start the coordinator before changing the devices of its users.",
        type: PanelProblems.CoordinatorNotRunning);

    private async Task<bool> IsUserAsync(string coordinatorId, int userId, CancellationToken ct) =>
        await users.GetByIdAsync(userId, ct) is { IsSystem: false } user && user.CoordinatorInstanceId == coordinatorId;
}
