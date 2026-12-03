using Server.Application.Coordinator.Messaging;
using Server.Application.Mappers;
using Server.Application.Coordinator.Roles;
using Shared.Enums;
using Shared.Models;
using Shared.Models.Requests.Coordinator;

namespace Server.Application.Coordinator.Handlers.Roles;

public class ReorderRolesHandler : IMessageHandler<CoordinatorReorderRolesRequest>
{
    private readonly IMessageSender _messageSender;
    private readonly IRoleService _roleService;

    public ReorderRolesHandler(IMessageSender messageSender, IRoleService roleService)
    {
        _messageSender = messageSender;
        _roleService = roleService;
    }

    public async Task<HandleMessageResult> HandleMessage(CoordinatorReorderRolesRequest? request, string connectionId)
    {
        if (request == null)
            return HandleMessageResult.ForbiddenRequest;

        var result = await _roleService.ReorderAsync(request.SenderId, request.RoleIds.ToList());
        _messageSender.SendMessageById(connectionId, request.Answer(result.Status.ToResult(),
            () => request.ToResponse(result.Value!.ToDtos())));

        return HandleMessageResult.NoError;
    }
}
