using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Sessions.Chat;
using Server.Application.Coordinator.Sessions.Hybrid;
using Server.Application.Coordinator.Users;
using Server.Application.Mappers;
using Server.Core.Models.User;
using Shared.Enums;
using Shared.Models;
using Shared.Models.DataTransferObjects;
using Shared.Models.Notifications.CoordinatorInfo;
using Shared.Models.Requests.Coordinator;

namespace Server.Application.Coordinator.Handlers.Users;

/// <summary>Gives the sender their contacts and blocked users.</summary>
public sealed class UserRelationsHandler(IUserRelations relations, IUserManager users, IMessageSender sender)
    : IMessageHandler<CoordinatorUserRelationsRequest>
{
    public async Task<HandleMessageResult> HandleMessage(CoordinatorUserRelationsRequest? request, string connectionId)
    {
        if (request == null)
            return HandleMessageResult.ForbiddenRequest;

        var kept = relations.Of(request.SenderId);
        // All at once: one by one would be a query for each contact that is not connected
        var all = kept.Count == 0 ? new Dictionary<int, UserModel>() : await users.GetAllUsersAsync();
        var answer = new List<UserRelationDTO>(kept.Count);
        foreach (var relation in kept)
            if (all.TryGetValue(relation.TargetUserId, out var user))
                answer.Add(relation.ToDto(user));

        sender.SendMessageById(connectionId, request.ToResponse(answer));
        return HandleMessageResult.NoError;
    }
}

public sealed class SetContactHandler(IUserRelations relations, IUserManager users, IMessageSender sender)
    : IMessageHandler<CoordinatorSetContactRequest>
{
    public async Task<HandleMessageResult> HandleMessage(CoordinatorSetContactRequest? request, string connectionId)
    {
        if (request == null)
            return HandleMessageResult.ForbiddenRequest;

        var (error, relation) = await relations.SetContactAsync(request.SenderId, request.TargetUserId, request.IsContact);
        var dto = relation?.ToDto(await users.GetUserAsync(request.TargetUserId));
        sender.SendMessageById(connectionId, request.Answer(error, () => request.ToResponse(dto!)));
        if (dto != null)
            sender.SendMessageByUserId(request.SenderId, new CoordinatorUserRelationChangedNotification(dto));
        return HandleMessageResult.NoError;
    }
}

/// <summary>
/// Blocks or unblocks a user: a call of the two in their direct chat ends, and the unread counts of the sender are
/// sent anew, as they leave out the messages of blocked users.
/// </summary>
public sealed class SetBlockedHandler(IUserRelations relations, IUserManager users, ChatReadService reads,
    IHybridSessionManager calls, IMessageSender sender) : IMessageHandler<CoordinatorSetBlockedRequest>
{
    public async Task<HandleMessageResult> HandleMessage(CoordinatorSetBlockedRequest? request, string connectionId)
    {
        if (request == null)
            return HandleMessageResult.ForbiddenRequest;

        var userId = request.SenderId;
        var isChange = relations.IsBlocked(userId, request.TargetUserId) != request.IsBlocked;
        var before = isChange ? await reads.GetStatesAsync(userId) : [];

        var (error, relation) = await relations.SetBlockedAsync(userId, request.TargetUserId, request.IsBlocked);
        var dto = relation?.ToDto(await users.GetUserAsync(request.TargetUserId));
        sender.SendMessageById(connectionId, request.Answer(error, () => request.ToResponse(dto!)));
        if (dto == null)
            return HandleMessageResult.NoError;

        sender.SendMessageByUserId(userId, new CoordinatorUserRelationChangedNotification(dto));
        if (!isChange)
            return HandleMessageResult.NoError;

        if (request.IsBlocked)
            await calls.EndDirectCallAsync(userId, request.TargetUserId);
        await reads.SendChangedAsync(userId, before);
        return HandleMessageResult.NoError;
    }
}
