using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Server.Application.Abstractions.Media;
using Server.Application.Abstractions.Persistence;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Moderation;
using Server.Application.Coordinator.Roles;
using Server.Application.Coordinator.Sessions.Chat;
using Server.Application.Coordinator.Users;
using Server.Application.Orchestrator.Control;
using Server.Asp.Web.Api;
using Server.Core.Models.Moderation;
using Server.Core.Models.User;
using Shared.Enums;

namespace Server.Asp.Tests.Web.Api;

public class ReportsControllerTests
{
    private const string Coordinator = "coordinator";
    private readonly Mock<IReportRepository> _repository = new();
    private readonly Mock<IMediaUploadRepository> _uploads = new();
    private readonly Mock<ICoordinatorControl> _control = new();
    private readonly ReportsController _controller;

    private readonly Report _report = new(7, Coordinator, 1, null,
        [new ReportComplaint(2, ReportReason.Spam, null, DateTimeOffset.UtcNow)], DateTimeOffset.UtcNow);

    public ReportsControllerTests()
    {
        _repository.Setup(r => r.GetAsync(Coordinator, 7)).ReturnsAsync(_report);
        _repository.Setup(r => r.GetListAsync(Coordinator, It.IsAny<int>())).ReturnsAsync([_report]);
        _repository.Setup(r => r.RemoveClosedAsync(Coordinator, It.IsAny<DateTimeOffset>())).ReturnsAsync([]);
        var users = new Mock<IUserManager>();
        users.Setup(u => u.GetAllUsersAsync()).ReturnsAsync(new Dictionary<int, UserModel>());
        users.Setup(u => u.GetAllConnectedUsers()).Returns(new Dictionary<int, UserModel>());
        var reports = new ReportService(NullLogger.Instance, _repository.Object, _uploads.Object,
            Mock.Of<IMediaStorage>(), Mock.Of<IChatSessionManager>(), users.Object, Mock.Of<ICoordinatorPermissions>(),
            Mock.Of<IMessageSender>(), () => null!, Coordinator, TimeProvider.System);
        _control.Setup(c => c.ReportsOf(Coordinator)).Returns(reports);
        _controller = new ReportsController(_control.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    [Fact]
    public async Task AStoppedCoordinator_ListsAndChangesNothing()
    {
        Assert.Equal(409, StatusOf((await _controller.Get("stopped")).Result));
        Assert.Equal(409, StatusOf((await _controller.SetClosed("stopped", 7, new(true))).Result));
        Assert.Equal(409, StatusOf((await _controller.DeleteMessage("stopped", 7)).Result));
        Assert.IsType<NotFoundResult>(await _controller.GetImage("stopped", "image", default));
    }

    [Fact]
    public async Task Reports_AreListed_AndClosedInTheNameOfTheSystemUser()
    {
        Assert.Equal(7, Assert.Single((await _controller.Get(Coordinator)).Value!).Id);

        Assert.Equal(7, (await _controller.SetClosed(Coordinator, 7, new(true))).Value!.Id);

        _repository.Verify(r => r.SetClosedAsync(7, It.IsNotNull<DateTimeOffset?>(), UserModel.SystemUserId));
    }

    [Fact]
    public async Task WhatIsNotThere_IsNotFound()
    {
        Assert.IsType<NotFoundResult>((await _controller.SetClosed(Coordinator, 8, new(true))).Result);
        // A report about a user has no message to delete
        Assert.IsType<NotFoundResult>((await _controller.DeleteMessage(Coordinator, 7)).Result);
        Assert.IsType<NotFoundResult>(await _controller.GetImage(Coordinator, "image", default));
    }

    private static int? StatusOf(ActionResult? result) => Assert.IsType<ObjectResult>(result).StatusCode;
}
