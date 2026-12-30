using Microsoft.Extensions.Logging;
using Server.Application.Coordinator.Connections;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Users;
using Shared.Enums;
using Shared.Models.Requests.Coordinator.Security;

namespace Server.Application.Coordinator.Handlers.Users.Security;

/// <summary>Deletes the account of the sender: answered first, then every connection of the user is closed.</summary>
public class UserDeleteAccountHandler(ILogger logger, IMessageSender messageSender, UserSecurityReplies replies,
    UserRemoval removal, IConnectionManager connectionManager) : IMessageHandler<UserDeleteAccountRequest>
{
    public async Task<HandleMessageResult> HandleMessage(UserDeleteAccountRequest? request, string connectionId)
    {
        if (request == null)
            return HandleMessageResult.ForbiddenRequest;

        if (!await replies.IsProvenAsync(request.SenderId, request.Proof))
        {
            messageSender.SendMessageById(connectionId, request.ToError(ErrorCode.ProofRequired));
            return HandleMessageResult.ForbiddenRequest;
        }

        // Taken before the deletion, which detaches the user from them
        var connections = connectionManager.GetUserConnections(request.SenderId);

        var result = await removal.RemoveAsync(request.SenderId);
        messageSender.SendMessageById(connectionId, request.Answer(result, request.ToResponse));
        if (result != null)
        {
            logger.LogWarning("User {UserId} failed to delete their account: {Result}", request.SenderId, result);
            return HandleMessageResult.NoError;
        }

        DeleteUserHandler.CloseDeleted(connections, request.SenderId);
        return HandleMessageResult.NoError;
    }
}
