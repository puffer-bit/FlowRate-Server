using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Server.Application.Orchestrator.SFUPool;
using Server.Application.Orchestrator.Settings;
using Server.Asp.Web.Api.Contracts;
using Server.Core.Models.Coordinator.Settings;
using Server.Infrastructure.Coordinator.LinkPreviews;
using Server.Infrastructure.Coordinator.WebClient;
using Server.Infrastructure.Networking;
using Server.Infrastructure.Push;

namespace Server.Asp.Web.Api;

/// <summary>
/// Coordinator settings for the browser control panel. Clients change the same settings through the coordinator,
/// so both go through <see cref="ICoordinatorSettingsService"/> and every open panel hears of a change either way.
/// </summary>
[Authorize]
[ApiController]
[Route(PanelRoutes.Api)]
[Produces("application/json")]
public class CoordinatorSettingsController(ICoordinatorSettingsService settingsService, ISfuNodeRegistry sfuNodes,
    PushSenderFactory pushSenders, WebClientFiles webClient, ILogger<CoordinatorSettingsController> logger)
    : ControllerBase
{
    private static readonly Uri DefaultCheckUrl = new("https://example.com/");

    /// <summary>The values a new coordinator starts with; the panel resets sections of its form to them.</summary>
    [HttpGet("coordinator-settings/defaults")]
    public ActionResult<CoordinatorSettingsDefaultsDto> GetDefaults() => CoordinatorSettingsContractsMapper.DefaultsDto;

    /// <summary>The browser client this server was built with, which the coordinators serve when turned on.</summary>
    [HttpGet("web-client")]
    public WebClientDto GetWebClient() => new(webClient.IsInstalled, webClient.IsInstalled ? webClient.Version : null);

    [HttpGet("coordinators/{id}/settings")]
    public async Task<ActionResult<CoordinatorSettingsDto>> GetSettings(string id, CancellationToken ct)
    {
        var model = await settingsService.GetAsync(id, ct);
        if (model == null)
            return NotFound();

        return model.ToSettingsDto(pushSenders.Transport);
    }

    [HttpPut("coordinators/{id}/settings")]
    [ProducesResponseType<CoordinatorSettingsDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CoordinatorSettingsDto>> UpdateSettings(string id,
        UpdateCoordinatorSettingsDto settings, CancellationToken ct)
    {
        var result = await settingsService.UpdateAsync(id, settings.ToChange(), settings.ExpectedRevision, ct);

        switch (result.Status)
        {
            case CoordinatorSettingsUpdateStatus.NotFound:
                return NotFound();

            case CoordinatorSettingsUpdateStatus.Conflict:
                return Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "The settings were changed elsewhere meanwhile.",
                    detail: "Load them again and repeat the change.");

            case CoordinatorSettingsUpdateStatus.Invalid:
                foreach (var (field, messages) in result.Errors)
                foreach (var message in messages)
                    ModelState.AddModelError(field, message);
                return ValidationProblem(ModelState);

            default:
                return result.Settings!.ToSettingsDto(pushSenders.Transport);
        }
    }

    /// <summary>
    /// Tries one service under a proxy from the form, before it is saved: a page fetched as for a preview, or the
    /// hosts the server sends pushes to. Nothing is changed and no push is sent.
    /// </summary>
    [HttpPost("coordinators/{id}/proxy/check")]
    [ProducesResponseType<ProxyCheckDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ProxyCheckDto>> CheckProxy(string id, ProxyCheckRequestDto request,
        CancellationToken ct)
    {
        var model = await settingsService.GetAsync(id, ct);
        if (model == null)
            return NotFound();

        var change = request.ToChange() with { LinkPreviews = ProxyRoute.Off, PushFcm = ProxyRoute.Off, PushRelay = ProxyRoute.Off };
        var errors = CoordinatorSettingsValidator.ValidateProxy(change, model.Proxy);
        if (request.Route != ProxyRoute.Off && !change.HasHost)
            errors = errors.Append(KeyValuePair.Create("Proxy.Host", new[] { "Enter the proxy to try." }))
                .ToDictionary();

        Uri? url = null;
        if (request.Service == ProxyService.LinkPreviews && !string.IsNullOrWhiteSpace(request.Url)
            && !(Uri.TryCreate(request.Url.Trim(), UriKind.Absolute, out url) && url.Scheme is "http" or "https"))
            errors = errors.Append(KeyValuePair.Create("Url", new[] { "Enter an http or https address." })).ToDictionary();

        if (errors.Count > 0)
        {
            foreach (var (field, messages) in errors)
            foreach (var message in messages)
                ModelState.AddModelError(field, message);
            return ValidationProblem(ModelState);
        }

        // The saved password goes with the saved username only, so that it is never sent to another account
        var current = model.Proxy;
        var keepsPassword = string.Equals(request.Username?.Trim(), current.Username, StringComparison.Ordinal);
        var proxy = (change with { RemovePassword = change.RemovePassword || !keepsPassword && change.NewPassword == null })
            .ToSettings(current);
        var options = new CoordinatorProxySettings(proxy.Host, proxy.Port, proxy.Username, proxy.Password,
                proxy.RemoteDns, linkPreviews: request.Route, pushFcm: request.Route, pushRelay: request.Route)
            .ToRouteOptions(request.Service);

        ProxyCheckResult result;
        if (request.Service == ProxyService.LinkPreviews)
        {
            using var fetcher = new LinkPreviewFetcher(logger, () => options);
            result = await fetcher.CheckAsync(url ?? DefaultCheckUrl, ct);
        }
        else if (pushSenders.Service != request.Service)
            result = new ProxyCheckResult(false, null, TimeSpan.Zero, null,
                "This server does not send pushes this way: see its push configuration.");
        else
            result = await pushSenders.CheckAsync(options, ct);

        return new ProxyCheckDto(result.Success, result.Route, Math.Round(result.Elapsed.TotalMilliseconds),
            result.Detail, result.Error);
    }

    /// <summary>Every stored node with the live status of its connection.</summary>
    [HttpGet("sfu-nodes")]
    public async Task<IReadOnlyList<SfuNodeDto>> GetSfuNodes(CancellationToken ct) =>
        (await settingsService.GetSfuNodesAsync(ct))
        .Select(node => node.ToDto(node.IsEnabled ? sfuNodes.GetStatus(node.Id) : null))
        .ToList();
}
