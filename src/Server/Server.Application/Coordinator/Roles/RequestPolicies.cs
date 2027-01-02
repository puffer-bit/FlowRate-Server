using Shared.Enums;
using Shared.Models;
using Shared.Models.Requests.Auth;
using Shared.Models.Requests.Coordinator;
using Shared.Models.Requests.Coordinator.Devices;
using Shared.Models.Requests.Coordinator.Security;
using Shared.Models.Requests.Heartbeat;
using Shared.Models.Requests.SessionActions.ChatSession;
using Shared.Models.Requests.SessionActions.Generic;
using Shared.Models.Requests.SessionActions.HybridSession;
using static Server.Application.Coordinator.Roles.RequestPolicy;

namespace Server.Application.Coordinator.Roles;

/// <summary>
/// What each request needs. Every request is listed, open ones too, so a new request is a decision rather than
/// a gap: an unlisted one is refused.
/// </summary>
public static class RequestPolicies
{
    public static RequestPolicy? Of(BaseMessage message) => message switch
    {
        AuthRequest or HeartbeatRequest => Open,
        ChatCallRequest => Open, // Call manager verifies membership and the selected device.

        CoordinatorInfoRequest or CoordinatorUserInfoRequest or CoordinatorUserSearchRequest
            or RegisterPushTokenRequest or UnregisterPushTokenRequest or MediaTokenRequest => Open,
        // What the sender keeps for themselves; whom it may be about is checked by the handlers
        CoordinatorUserRelationsRequest or CoordinatorSetContactRequest or CoordinatorSetBlockedRequest => Open,
        // Whether the sender sees what they report is checked by the report service
        CoordinatorReportMessageRequest or CoordinatorReportUserRequest => Open,
        CoordinatorReportsRequest or CoordinatorSetReportClosedRequest
            or CoordinatorDeleteReportedMessageRequest => Require(Permission.ManageReports),
        CoordinatorChangeUsernameRequest request => OnUser(request.SenderId, request.TargetUserId),
        CoordinatorSetAvatarRequest request => OnUser(request.SenderId, request.TargetUserId),
        CoordinatorSetUserStatusRequest or CoordinatorSetIdleRequest => Open,
        // Acting on oneself is refused by the handlers
        CoordinatorFreezeRequest request => Require(Permission.BanMembers).Against(request.TargetUserId),
        CoordinatorBanRequest request => Require(Permission.BanMembers).Against(request.TargetUserId),
        CoordinatorBansRequest or CoordinatorRevokeBanRequest => Require(Permission.BanMembers),
        CoordinatorDeleteUserRequest request => Require(Permission.BanMembers).Against(request.TargetUserId),
        CoordinatorSettingsRequest or CoordinatorUserListRequest => Require(Permission.ViewCoordinatorSettings),
        CoordinatorBotsRequest or CoordinatorCreateBotRequest => Require(Permission.ManageBots),
        CoordinatorBotLoginCodeRequest request => Require(Permission.ManageBots).Against(request.TargetUserId),
        CoordinatorDeleteBotRequest request => Require(Permission.ManageBots).Against(request.TargetUserId),
        CoordinatorUpdateSettingsRequest => Require(Permission.ManageCoordinatorSettings),

        // Role hierarchy depends on the role and the user, so the role service checks it
        CoordinatorRolesRequest => Open,
        CoordinatorCreateRoleRequest or CoordinatorUpdateRoleRequest or CoordinatorDeleteRoleRequest
            or CoordinatorReorderRolesRequest or CoordinatorAssignRoleRequest or CoordinatorUnassignRoleRequest
            => Require(Permission.ManageRoles),

        CreateSessionRequest { CreateSessionModel.SessionData: Shared.Models.Requests.SessionActions.Generic.Models.SessionData.ChatSessionCreateData { Kind: not ChatKind.ServerChannel, SessionType: SessionType.Chat } } => Open,
        CreateSessionRequest => Require(Permission.CreateSessions),
        ChangeGroupRequest request => InSession(request.SessionId, View),
        LeaveGroupRequest request => InSession(request.SessionId, View),
        SetGroupAvatarRequest request => InSession(request.SessionId, View),
        DeleteSessionRequest request => InSession(request.SessionId, Permission.ManageSessions),
        ChangeChatSessionSettingsRequest request => InSession(request.SessionId, Permission.ManageSessions),
        ChangeHybridSessionSettingsRequest request => InSession(request.SessionId, Permission.ManageSessions),
        // Which roles and permissions the sender may change, the handler checks
        ChangeSessionPermissionsRequest request =>
            InSession(request.SessionId, Permission.ManageSessions | Permission.ManageRoles),
        CreateSessionCategoryRequest or RenameSessionCategoryRequest or DeleteSessionCategoryRequest
            or MoveSessionCategoryRequest => Require(Permission.ManageSessions),
        // A session the sender may not see shows only to roles that see it; leaving is never refused
        MoveSessionRequest request => InSession(request.SessionId, Permission.ManageSessions),
        LeaveSessionRequest or SessionInfoRequest => Open,

        KickFromSessionRequest request =>
            InSession(request.SessionId, Permission.KickMembers).Against(request.TargetUserId),
        ApproveUserRequest request =>
            InSession(request.SessionId, Permission.ApproveMembers).Against(request.TargetUserId),
        RejectUserRequest request =>
            InSession(request.SessionId, Permission.ApproveMembers).Against(request.TargetUserId),

        HybridSessionJoinRequest request => InSession(request.SessionId, View | Permission.JoinSessions),
        HybridSessionStartVoiceRequest request => InSession(request.SessionId, View | Permission.Speak),
        HybridSessionSetMicrophoneMuteRequest { IsMuted: false } request =>
            InSession(request.SessionId, View | Permission.Speak),
        HybridSessionStartVideoRequest request => InSession(request.SessionId, View | Permission.ShareVideo),
        HybridSessionStartScreenShareRequest request => InSession(request.SessionId, View | Permission.ShareVideo),
        HybridSessionSetScreenDrawingRequest { IsAllowed: true } request =>
            InSession(request.SessionId, View | Permission.ShareVideo),
        HybridSessionDrawRequest request => InSession(request.SessionId, View),
        HybridSessionConnectTransportRequest request => InSession(request.SessionId, View),
        HybridSessionPeerListRequest request => InSession(request.SessionId, View),
        HybridSessionSetScreenShareWatchRequest request => InSession(request.SessionId, View),
        HybridSessionSetMediaSubscriptionRequest request => InSession(request.SessionId, View),
        HybridSessionResumeInboundsRequest request => InSession(request.SessionId, View),
        // Stopping and muting only take away, so they stay open to whoever is inside
        HybridSessionStopVideoRequest or HybridSessionStopScreenShareRequest
            or HybridSessionStopVoiceRequest or HybridSessionSetMicrophoneMuteRequest
            or HybridSessionSetSoundMuteRequest or HybridSessionSetAfkRequest
            or HybridSessionSetScreenDrawingRequest => Open,
        HybridSessionPokeRequest request => InSession(request.SessionId, View | Permission.PokeMembers),
        // The target session and the moved user's view of it, the handler checks
        HybridSessionMovePeerRequest request =>
            InSession(request.SessionId, View | Permission.MoveMembers).Against(request.TargetUserId),

        SendMessageRequest request => InSession(request.ChatId, View | Permission.SendMessages
            | (HasAttachments(request) ? Permission.AttachFiles : Permission.None)),
        // The view of the source chat and the right to attach files, the handler checks
        ForwardMessageRequest request => InSession(request.ChatId, View | Permission.SendMessages),
        ChatTypingRequest request => InSession(request.ChatId, View | Permission.SendMessages),
        ChatLinkPreviewRequest request => InSession(request.ChatId, View | Permission.SendMessages),
        SetMessagePinnedRequest request => InSession(request.ChatId, View | Permission.ManageMessages),
        ChatPinnedMessagesRequest request => InSession(request.ChatId, View),
        ChatHistoryWindowRequest request => InSession(request.ChatId, View),
        SetMessageReactionRequest request => InSession(request.ChatId, View | Permission.SendMessages),
        EditMessageRequest request => InSession(request.ChatId, View | Permission.SendMessages),
        // Deleting messages of others needs ManageMessages and, in a server channel, a role above the author;
        // the handler checks both, knowing the author
        DeleteMessageRequest request => InSession(request.ChatId, View),
        ChatSessionMessageRequest request => InSession(request.ChatId, View),
        ChatSessionHistoryPageRequest request => InSession(request.ChatId, View),
        ChatSessionChangesRequest request => InSession(request.ChatId, View),
        ChatMarkReadRequest request => InSession(request.ChatId, View),
        ChatMessageReadersRequest request => InSession(request.ChatId, View),
        ChatViewersRequest { Subscribe: false } => Open,
        ChatViewersRequest request => InSession(request.ChatId, View),
        ChatReadStatesRequest => Open,

        // The sender's own account; changes are proven with the current password and code by the handlers
        UserSecurityInfoRequest or UserSetPasswordRequest or UserTwoFactorSetupRequest or UserTwoFactorEnableRequest
            or UserTwoFactorDisableRequest or UserPasskeyOptionsRequest or UserPasskeyRegisterRequest
            or UserPasskeyDeleteRequest or UserRecoveryKeyResetRequest or UserDeleteAccountRequest or AccountDevicesRequest
            or AccountDeviceRevokeRequest or LogoutRequest or DeviceLinkInfoRequest or DeviceLinkApproveRequest
            or DeviceInviteRequest => Open,

        _ => null
    };

    /// <summary>
    /// What a bot may not do, whatever its roles: secure an account it has no factors for, link devices, get push
    /// notifications, keep contacts and blocked users, report, or manage bots.
    /// </summary>
    public static bool IsRefusedForBots(BaseMessage message) => message is
        UserSecurityInfoRequest or UserSetPasswordRequest or UserTwoFactorSetupRequest or UserTwoFactorEnableRequest
        or UserTwoFactorDisableRequest or UserPasskeyOptionsRequest or UserPasskeyRegisterRequest
        or UserPasskeyDeleteRequest or UserRecoveryKeyResetRequest or UserDeleteAccountRequest or DeviceLinkInfoRequest or DeviceLinkApproveRequest
            or DeviceInviteRequest
        or RegisterPushTokenRequest
        or CoordinatorUserRelationsRequest or CoordinatorSetContactRequest or CoordinatorSetBlockedRequest
        or CoordinatorReportMessageRequest or CoordinatorReportUserRequest
        or CoordinatorBotsRequest or CoordinatorCreateBotRequest or CoordinatorBotLoginCodeRequest
        or CoordinatorDeleteBotRequest;

    /// <summary>What a frozen user may still do: stay connected and read.</summary>
    public static bool IsAllowedWhenFrozen(BaseMessage message) => message switch
    {
        AuthRequest or HeartbeatRequest => true,

        CoordinatorInfoRequest or CoordinatorUserInfoRequest or CoordinatorUserSearchRequest
            or CoordinatorSettingsRequest or CoordinatorUserListRequest or CoordinatorRolesRequest or CoordinatorBansRequest
            or CoordinatorReportsRequest
            or RegisterPushTokenRequest or UnregisterPushTokenRequest or MediaTokenRequest => true,

        // A frozen user can be harmed like any other
        CoordinatorReportMessageRequest or CoordinatorReportUserRequest => true,

        // Whom to hear from stays the user's own choice
        CoordinatorUserRelationsRequest or CoordinatorSetContactRequest or CoordinatorSetBlockedRequest => true,

        LeaveSessionRequest or SessionInfoRequest => true,

        ChatPinnedMessagesRequest or ChatHistoryWindowRequest or ChatSessionMessageRequest or ChatSessionHistoryPageRequest
            or ChatSessionChangesRequest or ChatReadStatesRequest or ChatMarkReadRequest or ChatViewersRequest
            or ChatMessageReadersRequest => true,

        // Securing one's own account is never held back
        UserSecurityInfoRequest or UserSetPasswordRequest or UserTwoFactorSetupRequest or UserTwoFactorEnableRequest
            or UserTwoFactorDisableRequest or UserPasskeyOptionsRequest or UserPasskeyRegisterRequest
            or UserPasskeyDeleteRequest or UserRecoveryKeyResetRequest or UserDeleteAccountRequest or AccountDevicesRequest
            or AccountDeviceRevokeRequest or LogoutRequest or DeviceLinkInfoRequest or DeviceLinkApproveRequest
            or DeviceInviteRequest => true,

        _ => false
    };

    private const Permission View = Permission.ViewSessions;

    // An invalid request has no message, and is refused before it is handled
    private static bool HasAttachments(SendMessageRequest request) =>
        request.Message is { } message
        && message.Files.Count > 0;

    private static RequestPolicy OnUser(int senderId, int? userId) =>
        userId is { } id && id != senderId ? Require(Permission.ManageUsers).Against(id) : Open;
}
