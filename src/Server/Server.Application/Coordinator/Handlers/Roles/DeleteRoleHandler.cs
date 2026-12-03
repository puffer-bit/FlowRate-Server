using Server.Application.Coordinator.Messaging;
using Server.Application.Mappers;
using Server.Application.Coordinator.Roles;
using Shared.Enums;
using Shared.Models;
using Shared.Models.Requests.Coordinator;

namespace Server.Application.Coordinator.Handlers.Roles;

public class DeleteRoleHandler : IMessageHandler<CoordinatorDeleteRoleRequest>
{
    private readonly IMessageSender _messageSender;
    private readonly IRoleService _roleService;

    public DeleteRoleHandler(IMessageSender messageSender, IRoleService roleService)
    {
        _messageSender = messageSender;
        _roleService = roleService;
    }

    public async Task<HandleMessageResult> HandleMessage(CoordinatorDeleteRoleRequest? request, string connectionId)
    {
        if (request == null)
            return HandleMessageResult.ForbiddenRequest;

        var result = await _roleService.DeleteAsync(request.SenderId, request.RoleId);
        _messageSender.SendMessageById(connectionId, request.Answer(result.Status.ToResult(), request.ToResponse));

        return HandleMessageResult.NoError;
    }
}
