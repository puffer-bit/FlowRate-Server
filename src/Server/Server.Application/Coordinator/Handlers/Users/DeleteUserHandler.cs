using Microsoft.Extensions.Logging;
using Server.Application.Coordinator.Connections;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Users;
using Server.Core.Models.User;
using Shared.Enums;
using Shared.Enums.User;
using Shared.Models;
using Shared.Models.Notifications.CoordinatorInfo;
using Shared.Models.Requests.Coordinator;

namespace Server.Application.Coordinator.Handlers.Users;

/// <summary>Deletes a user and closes their connection.</summary>
public class DeleteUserHandler : IMessageHandler<CoordinatorDeleteUserRequest>
{
    private readonly ILogger _logger;
    private readonly IMessageSender _messageSender;
    private readonly UserRemoval _removal;
    private readonly IConnectionManager _connectionManager;

    public DeleteUserHandler(ILogger logger, IMessageSender messageSender, UserRemoval removal,
        IConnectionManager connectionManager)
    {
        _logger = logger;
        _messageSender = messageSender;
        _removal = removal;
        _connectionManager = connectionManager;
    }

    public async Task<HandleMessageResult> HandleMessage(CoordinatorDeleteUserRequest? request, string connectionId)
    {
        if (request == null)
            return HandleMessageResult.ForbiddenRequest;

        var userId = request.TargetUserId;
        if (userId == request.SenderId || userId == UserModel.SystemUserId)
        {
            _messageSender.SendMessageById(connectionId, request.ToError(ErrorCode.CannotTargetSelf));
            return HandleMessageResult.NoError;
        }

        var connections = _connectionManager.GetUserConnections(userId);

        var result = await _removal.RemoveAsync(userId);
        _messageSender.SendMessageById(connectionId, request.Answer(result, request.ToResponse));

        if (result != null)
        {
            _logger.LogTrace("User {SenderId} failed to delete user {Id}: {Result}", request.SenderId, userId, result);
            return HandleMessageResult.NoError;
        }

        CloseDeleted(connections, userId);
        return HandleMessageResult.NoError;
    }

    /// <summary>Tells the connections of a deleted user so and closes them.</summary>
    internal static void CloseDeleted(IEnumerable<IClientConnection> connections, int userId)
    {
        foreach (var connection in connections)
        {
            connection.Send(new CoordinatorUserDeletedNotification(userId));
            connection.Close();
        }
    }
}
