using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Moderation;
using Shared.Models.Requests.Coordinator;

namespace Server.Application.Coordinator.Handlers.Users;

public sealed class ReportMessageHandler(ReportService reports, IMessageSender sender)
    : IMessageHandler<CoordinatorReportMessageRequest>
{
    public async Task<HandleMessageResult> HandleMessage(CoordinatorReportMessageRequest? request, string connectionId)
    {
        if (request == null) return HandleMessageResult.ForbiddenRequest;
        var error = await reports.ReportMessageAsync(request.SenderId, request.ChatId, request.MessageId,
            request.Reason, request.Comment);
        sender.SendMessageById(connectionId, request.Answer(error, request.ToResponse));
        return HandleMessageResult.NoError;
    }
}

public sealed class ReportUserHandler(ReportService reports, IMessageSender sender)
    : IMessageHandler<CoordinatorReportUserRequest>
{
    public async Task<HandleMessageResult> HandleMessage(CoordinatorReportUserRequest? request, string connectionId)
    {
        if (request == null) return HandleMessageResult.ForbiddenRequest;
        var error = await reports.ReportUserAsync(request.SenderId, request.TargetUserId, request.Reason,
            request.Comment);
        sender.SendMessageById(connectionId, request.Answer(error, request.ToResponse));
        return HandleMessageResult.NoError;
    }
}

public sealed class ReportsHandler(ReportService reports, IMessageSender sender)
    : IMessageHandler<CoordinatorReportsRequest>
{
    public async Task<HandleMessageResult> HandleMessage(CoordinatorReportsRequest? request, string connectionId)
    {
        if (request == null) return HandleMessageResult.ForbiddenRequest;
        sender.SendMessageById(connectionId, request.ToResponse(await reports.ListAsync(request.SenderId)));
        return HandleMessageResult.NoError;
    }
}

public sealed class SetReportClosedHandler(ReportService reports, IMessageSender sender)
    : IMessageHandler<CoordinatorSetReportClosedRequest>
{
    public async Task<HandleMessageResult> HandleMessage(CoordinatorSetReportClosedRequest? request, string connectionId)
    {
        if (request == null) return HandleMessageResult.ForbiddenRequest;
        var (error, report) = await reports.SetClosedAsync(request.SenderId, request.ReportId, request.IsClosed);
        sender.SendMessageById(connectionId, request.Answer(error, () => request.ToResponse(report!)));
        return HandleMessageResult.NoError;
    }
}

public sealed class DeleteReportedMessageHandler(ReportService reports, IMessageSender sender)
    : IMessageHandler<CoordinatorDeleteReportedMessageRequest>
{
    public async Task<HandleMessageResult> HandleMessage(CoordinatorDeleteReportedMessageRequest? request,
        string connectionId)
    {
        if (request == null) return HandleMessageResult.ForbiddenRequest;
        var (error, report) = await reports.DeleteMessageAsync(request.SenderId, request.ReportId);
        sender.SendMessageById(connectionId, request.Answer(error, () => request.ToResponse(report!)));
        return HandleMessageResult.NoError;
    }
}
