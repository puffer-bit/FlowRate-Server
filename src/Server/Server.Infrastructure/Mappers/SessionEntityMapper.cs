using Server.Core.Models;
using Server.Core.Models.HybridSession;
using Server.Core.Models.TextChat;
using Server.Database.Entities;
using Server.Database.Entities.TextChat;

namespace Server.Infrastructure.Mappers;

public static class SessionEntityMapper
{
    // -----------------------------------------------------------------
    // Hybrid session
    // -----------------------------------------------------------------

    public static HybridSessionModel ToModel(this HybridSessionEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);

        return new HybridSessionModel(entity.Id, entity.CoordinatorInstanceId, entity.Name, ToCapacity(entity.Capacity),
            entity.EngineType, entity.IsHostMustApprove);
    }

    public static List<HybridSessionModel> ToModelList(this IEnumerable<HybridSessionEntity>? entities)
    {
        if (entities == null) return new List<HybridSessionModel>();
        return entities.Select(e => e.ToModel()).ToList();
    }

    /// <summary>
    /// Maps what the model knows; ExpiresAt, IsActive, ConnectedUsersCount and HostPeerId
    /// are managed by the repository/orchestrator.
    /// </summary>
    public static HybridSessionEntity ToEntity(this HybridSessionModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        return new HybridSessionEntity
        {
            Id = model.Id,
            CoordinatorInstanceId = model.CoordinatorInstanceId,
            Name = model.Name,
            EngineType = model.EngineType,
            Capacity = model.Capacity,
            IsHostMustApprove = model.IsApprovalRequired,
            CreatedAt = DateTimeOffset.UtcNow
        };
    }

    // -----------------------------------------------------------------
    // Chat session
    // -----------------------------------------------------------------

    public static ChatSessionModel ToModel(this ChatSessionEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);

        var options = new ChatSessionOptions(
            entity.IsReadOnly,
            entity.IsAttachmentsAllowed,
            entity.IsVoiceMessagesAllowed,
            entity.IsVideoMessagesAllowed,
            entity.IsDelayedMessagesAllowed);

        var model = new ChatSessionModel(entity.Id, entity.CoordinatorInstanceId, entity.Name,
            entity.CreatorUserId, entity.AdminUserId, options, entity.Description, entity.IconPath, entity.IsArchived);
        model.SetAudience(entity.Kind, entity.Members.Select(member => member.UserId));
        return model;
    }

    public static List<ChatSessionModel> ToModelList(this IEnumerable<ChatSessionEntity>? entities)
    {
        if (entities == null) return new List<ChatSessionModel>();
        return entities.Select(e => e.ToModel()).ToList();
    }

    public static ChatSessionEntity ToEntity(this ChatSessionModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        return new ChatSessionEntity
        {
            Id = model.Id,
            CoordinatorInstanceId = model.CoordinatorInstanceId,
            Kind = model.Kind,
            Members = model.MemberIds.Select(userId => new ChatSessionMemberEntity
            {
                ChatSessionId = model.Id,
                UserId = userId,
                AccountId = userId,
                JoinedAt = DateTimeOffset.UtcNow
            }).ToList(),
            DirectKey = model.Kind == Shared.Enums.ChatKind.Direct
                ? model.CoordinatorInstanceId + ":" + string.Join(":", model.MemberIds.Order()) : null,
            CreatorUserId = model.CreatorUserId,
            AdminUserId = model.OwnerUserId,
            Name = model.Name,
            Description = model.Description,
            IconPath = model.AvatarUrl,
            IsReadOnly = model.Options.IsReadOnly,
            IsArchived = model.IsArchived,
            IsAttachmentsAllowed = model.Options.IsAttachmentsAllowed,
            IsVoiceMessagesAllowed = model.Options.IsVoiceMessagesAllowed,
            IsVideoMessagesAllowed = model.Options.IsVideoMessagesAllowed,
            IsDelayedMessagesAllowed = model.Options.IsDelayedMessagesAllowed
        };
    }

    // -----------------------------------------------------------------
    // Any session
    // -----------------------------------------------------------------

    public static SessionModel? ToModel(this SessionEntity? entity) => entity switch
    {
        null => null,
        HybridSessionEntity hybrid => hybrid.ToModel(),
        ChatSessionEntity chat => chat.ToModel(),
        _ => throw new NotSupportedException($"Unknown session entity {entity.GetType().Name}.")
    };

    // Rows written before capacity was validated may hold 0 or another non-positive value
    private static int ToCapacity(int capacity) => capacity > 0 ? capacity : HybridSessionModel.NoCapacityLimit;
}
