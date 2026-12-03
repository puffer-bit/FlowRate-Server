using Server.Application.Coordinator.Messaging;
using Server.Application.Mappers;
using Server.Application.Coordinator.Roles;
using Shared.Enums;
using Shared.Models;
using Shared.Models.Requests.Coordinator;

namespace Server.Application.Coordinator.Handlers.Roles;

public class CreateRoleHandler : IMessageHandler<CoordinatorCreateRoleRequest>
{
    private readonly IMessageSender _messageSender;
    private readonly IRoleService _roleService;

    public CreateRoleHandler(IMessageSender messageSender, IRoleService roleService)
    {
        _messageSender = messageSender;
        _roleService = roleService;
    }

    public async Task<HandleMessageResult> HandleMessage(CoordinatorCreateRoleRequest? request, string connectionId)
    {
        if (request == null)
            return HandleMessageResult.ForbiddenRequest;

        var result = await _roleService.CreateAsync(request.SenderId, request.Role.ToChange());
        _messageSender.SendMessageById(connectionId, request.Answer(result.Status.ToResult(),
            () => request.ToResponse(result.Value!.ToDto())));

        return HandleMessageResult.NoError;
    }
}
