using Server.Application.Orchestrator.SFUPool;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Server.Infrastructure.Options;
using Server.Infrastructure.Push;
using Server.Application.Orchestrator.Settings;
using Server.Asp.Web.Api;
using Server.Asp.Web.Api.Contracts;
using Server.Application.Abstractions.Push;
using Server.Core.Models.Coordinator;
using Server.Core.Models.Coordinator.Settings;

namespace Server.Asp.Tests.Web.Api;

public class CoordinatorSettingsControllerTests
{
    private static readonly IReadOnlyDictionary<string, string[]> NoErrors = new Dictionary<string, string[]>();

    private readonly Mock<ICoordinatorSettingsService> _service = new();
    private readonly CoordinatorInstanceModel _model =
        CoordinatorInstanceModel.Create("coordinator", "127.0.0.1", 5000, DateTimeOffset.UtcNow, passwordHash: "old-hash");
    private readonly CoordinatorSettingsController _controller;

    public CoordinatorSettingsControllerTests()
    {
        _service.Setup(s => s.GetAsync(_model.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_model);
        _controller = new CoordinatorSettingsController(_service.Object, new Mock<ISfuNodeRegistry>().Object,
            new PushSenderFactory(new PushOptions()),
            new Server.Infrastructure.Coordinator.WebClient.WebClientFiles(Path.Combine(Path.GetTempPath(), "flowrate-no-web-client")),
            NullLogger<CoordinatorSettingsController>.Instance);
    }

    [Fact]
    public async Task Get_Unknown_IsNotFound()
    {
        var result = await _controller.GetSettings("missing", default);

        Assert.IsType<NotFoundResult>(result.Result);
    }

    [Fact]
    public async Task Get_TellsWhetherThereIsAPasswordButNotTheHash()
    {
        var settings = (await _controller.GetSettings(_model.Id, default)).Value!;

        Assert.True(settings.IsPasswordProtected);
        Assert.Equal("coordinator", settings.Name);
    }

    [Fact]
    public async Task Update_HandsTheChangeAndTheRevisionToTheService()
    {
        Answer(CoordinatorSettingsUpdateStatus.Updated);

        var result = await _controller.UpdateSettings(_model.Id, Update(expectedRevision: 4), default);

        Assert.Equal("coordinator", result.Value!.Name);
        _service.Verify(s => s.UpdateAsync(_model.Id, It.Is<CoordinatorSettingsChange>(c =>
            c.Name == "Renamed" && c.Port == 6000 && c.HeartbeatTimeoutSeconds == 30 && c.MotdText == "Hello"
            && c.SfuNodeIds.SequenceEqual(new[] { 2 }) && c.NewPassword == "secret"
            && c.MaxUnattachedUploadsPerUser == 5 && c.MediaTokenLifetimeMinutes == 3
            && c.RateLimits.ChatWrite == new RequestRateChange(50, 10) && c.RateLimits.MaxConnectionsPerIp == 100), 4,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Update_OfAChangedRevision_IsAConflict()
    {
        Answer(CoordinatorSettingsUpdateStatus.Conflict);

        var result = await _controller.UpdateSettings(_model.Id, Update(), default);

        var problem = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(409, problem.StatusCode);
    }

    [Fact]
    public async Task Update_WithRefusedValues_IsAValidationProblemByField()
    {
        Answer(CoordinatorSettingsUpdateStatus.Invalid,
            new Dictionary<string, string[]> { [CoordinatorSettingsFields.SfuNodeIds] = ["There is no SFU node 9."] });

        var result = await _controller.UpdateSettings(_model.Id, Update(), default);

        var problem = Assert.IsType<ValidationProblemDetails>(Assert.IsType<ObjectResult>(result.Result).Value);
        Assert.Equal(["There is no SFU node 9."], problem.Errors[CoordinatorSettingsFields.SfuNodeIds]);
    }

    [Fact]
    public async Task Update_OfAnUnknownCoordinator_IsNotFound()
    {
        _service.Setup(s => s.UpdateAsync(It.IsAny<string>(), It.IsAny<CoordinatorSettingsChange>(),
                It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CoordinatorSettingsUpdateResult.NotFound);

        var result = await _controller.UpdateSettings("missing", Update(), default);

        Assert.IsType<NotFoundResult>(result.Result);
    }

    [Fact]
    public async Task Get_TellsTheProxyButNotItsPassword()
    {
        _model.SetProxy(new CoordinatorProxySettings("proxy.local", 1080, "user", "secret",
            linkPreviews: ProxyRoute.Fallback));

        var proxy = (await _controller.GetSettings(_model.Id, default)).Value!.Proxy!;

        Assert.Equal(("proxy.local", 1080, "user", true, ProxyRoute.Fallback),
            (proxy.Host, proxy.Port, proxy.Username, proxy.HasPassword, proxy.LinkPreviews));
        Assert.Equal(PushTransport.None, (await _controller.GetSettings(_model.Id, default)).Value!.PushTransport);
    }

    [Fact]
    public async Task CheckProxy_WithAWrongProxy_IsAValidationProblem()
    {
        var result = await _controller.CheckProxy(_model.Id, new ProxyCheckRequestDto
        {
            Service = ProxyService.LinkPreviews, Route = ProxyRoute.Always, Host = "socks5://proxy", Port = 1080
        }, default);

        var problem = Assert.IsType<ValidationProblemDetails>(Assert.IsType<ObjectResult>(result.Result).Value);
        Assert.Contains("Proxy.Host", problem.Errors.Keys);
    }

    [Fact]
    public async Task CheckProxy_OfPushesThisServerDoesNotSend_SaysSo()
    {
        var result = (await _controller.CheckProxy(_model.Id, new ProxyCheckRequestDto
        {
            Service = ProxyService.PushFcm, Route = ProxyRoute.Always, Host = "127.0.0.1", Port = 1
        }, default)).Value!;

        Assert.False(result.Success);
        Assert.Contains("does not send pushes", result.Error);
    }

    private void Answer(CoordinatorSettingsUpdateStatus status, IReadOnlyDictionary<string, string[]>? errors = null) =>
        _service.Setup(s => s.UpdateAsync(_model.Id, It.IsAny<CoordinatorSettingsChange>(), It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CoordinatorSettingsUpdateResult(status, _model, errors ?? NoErrors));

    private static UpdateCoordinatorSettingsDto Update(long expectedRevision = 0) => new()
    {
        ExpectedRevision = expectedRevision,
        Name = "Renamed",
        Ip = "127.0.0.1",
        Port = 6000,
        NewPassword = "secret",
        MaxOnlineUsers = 10,
        MaxUsers = 100,
        Motd = new MotdSettingsDto { IsEnabled = true, Text = "Hello" },
        Heartbeat = new HeartbeatSettingsDto { IntervalSeconds = 5, TimeoutSeconds = 30 },
        Media = new MediaSettingsDto { MaxFileSizeBytes = 1024, StorageQuotaBytes = 0 },
        Uploads = new UploadSettingsDto { MaxUnattachedPerUser = 5, UnattachedLifetimeHours = 2, TokenLifetimeMinutes = 3 },
        RateLimits = new RateLimitSettingsDto
        {
            ChatWrite = new RequestRateDto { Count = 50, PeriodSeconds = 10 }, MaxConnectionsPerIp = 100
        },
        SfuNodeIds = [2]
    };
}
