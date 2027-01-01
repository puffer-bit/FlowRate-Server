using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using Server.Application.Orchestrator.Control;
using Server.Core.Models.User;
using Shared.Enums;
using Shared.Models.DataTransferObjects;

namespace Server.Asp.Web.Api;

/// <summary>What the users of a coordinator reported. Only a running coordinator lists and changes it.</summary>
[Authorize]
[ApiController]
[Route(PanelRoutes.Coordinator + "/reports")]
public class ReportsController(ICoordinatorControl control) : ControllerBase
{
    public record SetReportClosed(bool IsClosed);

    /// <summary>The open reports and the last closed ones.</summary>
    [HttpGet]
    public async Task<ActionResult<List<ReportDTO>>> Get(string id) =>
        control.ReportsOf(id) is { } reports ? await reports.ListAsync(UserModel.SystemUserId) : NotRunning();

    [HttpPut("{reportId:int}/closed")]
    public async Task<ActionResult<ReportDTO>> SetClosed(string id, int reportId, SetReportClosed change) =>
        control.ReportsOf(id) is { } reports
            ? Answer(await reports.SetClosedAsync(UserModel.SystemUserId, reportId, change.IsClosed))
            : NotRunning();

    /// <summary>Deletes the reported message; the report stays open.</summary>
    [HttpDelete("{reportId:int}/message")]
    public async Task<ActionResult<ReportDTO>> DeleteMessage(string id, int reportId) =>
        control.ReportsOf(id) is { } reports
            ? Answer(await reports.DeleteMessageAsync(UserModel.SystemUserId, reportId))
            : NotRunning();

    /// <summary>A reduced image kept with a report, by the last part of its preview path.</summary>
    [HttpGet("images/{uploadId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetImage(string id, string uploadId, CancellationToken ct)
    {
        if (control.ReportsOf(id) is not { } reports
            || await reports.OpenPreviewAsync(UserModel.SystemUserId, uploadId, ct) is not { } file)
            return NotFound();
        Response.Headers[HeaderNames.CacheControl] = "private, max-age=3600";
        Response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
        return File(file.Content, file.MimeType);
    }

    private ObjectResult NotRunning() => Problem(statusCode: 409,
        title: "Start the coordinator to see and change its reports.", type: PanelProblems.CoordinatorNotRunning);

    private ActionResult<ReportDTO> Answer((ErrorCode? Error, ReportDTO? Report) result) => result switch
    {
        { Error: null, Report: { } report } => report,
        { Error: ErrorCode.ReportNotFound } => NotFound(),
        { Error: ErrorCode.Conflict } => Problem(statusCode: 409, title: "There is a newer open report about the same."),
        _ => Problem(statusCode: 400, title: "The report could not be changed.")
    };
}
