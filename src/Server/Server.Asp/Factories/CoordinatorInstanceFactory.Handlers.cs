using Server.Core.Models.Coordinator;
using Server.Infrastructure.Coordinator.Connection.Gateway;
using Server.Application.Coordinator.Sessions.Chat;
using Server.Application.Coordinator.Sessions.Hybrid;
using Server.Application.Coordinator.Notifications;
using Server.Infrastructure.Coordinator.Services;
using Server.Application.Orchestrator.SFUPool;
using Server.Application.Coordinator;
using Server.Application.Coordinator.Connections;
using Server.Application.Coordinator.Users;
using Server.Application.Abstractions.Gateway;
using Server.Application.Coordinator.Events;
using Server.Application.Coordinator.Authentication;
using Server.Application.Coordinator.Handlers.Hybrid;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Heartbeat;
using Server.Application.Coordinator.Sessions;
using Server.Application.Coordinator.Sessions.Layout;
using Server.Application.Coordinator.Handlers.Authentication;
using Server.Application.Coordinator.Handlers.CoordinatorInfo;
using Server.Application.Coordinator.Handlers.Heartbeat;
using Server.Application.Coordinator.Handlers.Chat;
using Server.Application.Coordinator.Handlers.Sessions;
using Server.Application.Coordinator.Handlers.Users;
using Server.Application.Abstractions.Factories;
using Server.Asp.Web.Realtime;
using Server.Application.Abstractions.Persistence;
using Server.Application.Abstractions.Push;
using Server.Application.Coordinator.Handlers.Push;
using Server.Application.Coordinator.Handlers.Media;
using Server.Application.Coordinator.Media;
using Server.Core.Models.Coordinator.Settings;
using Server.Application.Abstractions.Media;
using Server.Infrastructure.Coordinator.Media;
using Server.Infrastructure.Coordinator.Push;
using Server.Application.Coordinator.Push;
using Microsoft.Extensions.Options;
using Server.Application.Coordinator.Connections.RateLimiting;
using Server.Infrastructure.Options;
using Server.Application.Coordinator.Settings;
using Server.Application.Coordinator.Handlers.Settings;
using Server.Application.Coordinator.Handlers.Roles;
using Server.Application.Coordinator.Roles;
using Server.Application.Coordinator.Handlers.Users.Security;
using Server.Application.Coordinator.Moderation;
using Server.Application.Coordinator.Handlers.Users.Devices;
using Server.Core.Models.Moderation;
using Server.Application.Coordinator.LinkPreviews;
using Server.Infrastructure.Coordinator.LinkPreviews;
using Server.Infrastructure.Networking;

namespace Server.Asp.Factories;

// The request handlers of a coordinator, by area
public partial class CoordinatorInstanceFactory
{
    /// <summary>The services of one coordinator that its request handlers use.</summary>
    private sealed record Parts(
        string Id,
        ILogger Logger,
        TimeProvider Time,
        ICoordinatorInstanceContext Context,
        IMessageSender Sender,
        IConnectionManager Connections,
        IHeartbeatManager Heartbeat,
        IAuthenticator Authenticator,
        IUserManager UserManager,
        ISessionManager SessionManager,
        ISessionLayoutService SessionLayout,
        IChatSessionManager ChatSessions,
        IHybridSessionManager HybridSessions,
        IMediaService Media,
        ChatReadService ReadService,
        ICoordinatorPermissions Permissions,
        SessionVisibility Visibility,
        ModerationService Moderation,
        UserSessions Devices,
        IPushSender PushSender,
        IRoleService Roles,
        IUserSecurityService UserSecurity,
        IUserRelations Relations,
        ReportService Reports)
    {
        /// <summary>One per coordinator: logins and security changes count wrong proofs of an account together.</summary>
        public AccountProofThrottle ProofThrottle { get; } = new(Time);
    }

    private IEnumerable<IMessageHandler> CreateMessageHandlers(Parts p) =>
        LoginHandlers(p).Concat(SecurityHandlers(p)).Concat(SessionHandlers(p)).Concat(VoiceHandlers(p))
            .Concat(ChatHandlers(p)).Concat(UserHandlers(p)).Concat(CoordinatorHandlers(p));

    /// <summary>Logging in, devices of the account and logging out.</summary>
    private IEnumerable<IMessageHandler> LoginHandlers(Parts p)
    {
        var users = Get<IUserRepository>();
        var loginNonces = new LoginNonces(p.Time);
        var userLogin = new UserLogin(p.UserManager, p.Devices, p.Moderation);
        var pendingLogins = new PendingLogins(p.Time);
        var deviceLinks = new DeviceLinks(p.Time);
        var loginReplies = new LoginReplies(p.Sender, p.Connections);
        var secondStage = new SecondStageAuthentication(p.Logger, loginReplies, userLogin, pendingLogins, p.ProofThrottle);
        yield return new LoginChallengeHandler(loginReplies, loginNonces, p.Id);
        yield return new LoginHandler(p.Logger, loginReplies, p.Authenticator, userLogin, loginNonces, pendingLogins, users,
            Get<IUserLoginCodeRepository>(), p.Id, p.Time);
        yield return new LoginProofHandler(p.Authenticator, secondStage);
        yield return new LoginPasskeyHandler(p.Authenticator, secondStage);
        yield return new DeviceLinkStartHandler(loginReplies, p.Authenticator, userLogin, deviceLinks, p.Connections);
        yield return new AccountDevicesHandler(p.Sender, p.Connections, p.Devices);
        yield return new AccountDeviceRevokeHandler(p.Sender, p.Connections, p.Devices);
        yield return new LogoutHandler(p.Sender, p.Connections, p.Devices);
        yield return new DeviceLinkInfoHandler(p.Sender, deviceLinks);
        yield return new DeviceInviteHandler(p.Sender, deviceLinks);
        yield return new DeviceLinkApproveHandler(p.Sender, p.Connections, deviceLinks, userLogin);
    }

    private UserRemoval RemovalOf(Parts p) =>
        new(p.Logger, p.UserManager, p.Media, Get<IPushDeviceRepository>(), p.Id);

    /// <summary>Password, two-factor, passkeys, the recovery key and the deletion of the account of the user.</summary>
    private IEnumerable<IMessageHandler> SecurityHandlers(Parts p)
    {
        var users = Get<IUserRepository>();
        var securityReplies = new UserSecurityReplies(p.UserSecurity, p.ProofThrottle);
        yield return new UserSecurityInfoHandler(p.Sender, securityReplies);
        yield return new UserSetPasswordHandler(p.Sender, securityReplies);
        yield return new UserTwoFactorSetupHandler(p.Sender, securityReplies);
        yield return new UserTwoFactorEnableHandler(p.Sender, securityReplies);
        yield return new UserTwoFactorDisableHandler(p.Sender, securityReplies);
        yield return new UserPasskeyOptionsHandler(p.Sender, securityReplies);
        yield return new UserPasskeyRegisterHandler(p.Sender, securityReplies);
        yield return new UserPasskeyDeleteHandler(p.Sender, securityReplies);
        yield return new UserRecoveryKeyResetHandler(p.Sender, securityReplies, users);
        yield return new UserDeleteAccountHandler(p.Logger, p.Sender, securityReplies, RemovalOf(p), p.Connections);
    }

    /// <summary>Creating, changing and arranging sessions and groups.</summary>
    private IEnumerable<IMessageHandler> SessionHandlers(Parts p)
    {
        yield return New<CreateSessionHandler>(p.SessionManager, p.Sender, p.UserManager);
        yield return New<LeaveSessionHandler>(p.HybridSessions, p.Sender);
        yield return New<DeleteSessionHandler>(p.SessionManager, p.Sender);
        yield return new ChangeGroupHandler(p.ChatSessions, p.UserManager, p.Sender);
        yield return new LeaveGroupHandler(p.ChatSessions, p.Sender);
        yield return new SetGroupAvatarHandler(p.ChatSessions, p.Media, p.Sender);
        yield return new ChangeChatSessionSettingsHandler(p.ChatSessions, p.Sender);
        yield return new ChangeHybridSessionSettingsHandler(p.HybridSessions, p.Sender);
        yield return new ChangeSessionPermissionsHandler(p.SessionManager, p.Permissions, p.Visibility, p.Sender);
        yield return new CreateSessionCategoryHandler(p.SessionLayout, p.Sender);
        yield return new RenameSessionCategoryHandler(p.SessionLayout, p.Sender);
        yield return new DeleteSessionCategoryHandler(p.SessionLayout, p.Sender);
        yield return new MoveSessionHandler(p.SessionLayout, p.Sender);
        yield return new MoveSessionCategoryHandler(p.SessionLayout, p.Sender);
        yield return New<KickFromSessionHandler>(p.HybridSessions, p.Sender);
        yield return New<ApproveInSessionHandler>(p.HybridSessions, p.Sender);
        yield return New<RejectInSessionHandler>(p.HybridSessions, p.Sender);
    }

    /// <summary>Calls, voice, cameras and screens in hybrid sessions.</summary>
    private IEnumerable<IMessageHandler> VoiceHandlers(Parts p)
    {
        yield return new Server.Application.Coordinator.Handlers.Chat.ChatCallHandler(p.HybridSessions, p.Sender);
        yield return new HybridSessionJoinHandler(p.HybridSessions, p.Sender, p.Permissions, p.UserManager);
        yield return New<HybridSessionConnectHandler>(p.HybridSessions, p.Sender);
        yield return New<HybridSessionPeerListRequestHandler>(p.HybridSessions, p.Sender, p.SessionManager);
        yield return New<HybridSessionStartVideoShareHandler>(p.HybridSessions, p.Sender);
        yield return New<HybridSessionStopVideoShareHandler>(p.HybridSessions, p.Sender);
        yield return New<HybridSessionStartScreenShareHandler>(p.HybridSessions, p.Sender);
        yield return New<HybridSessionStopScreenShareHandler>(p.HybridSessions, p.Sender);
        yield return New<HybridSessionSetScreenShareWatchHandler>(p.HybridSessions, p.Sender);
        yield return New<HybridSessionResumeInboundsHandler>(p.HybridSessions, p.Sender);
        yield return New<HybridSessionSetMediaSubscriptionHandler>(p.HybridSessions, p.Sender);
        yield return New<HybridSessionStartVoiceShareHandler>(p.HybridSessions, p.Sender);
        yield return New<HybridSessionStopVoiceShareHandler>(p.HybridSessions, p.Sender);
        yield return New<HybridSessionSetMicrophoneMuteHandler>(p.HybridSessions, p.Sender);
        yield return New<HybridSessionSetSoundMuteHandler>(p.HybridSessions, p.Sender);
        yield return New<HybridSessionSetAfkHandler>(p.HybridSessions, p.Sender);
        yield return new HybridSessionSetScreenDrawingHandler(p.HybridSessions, p.Sender);
        yield return new HybridSessionDrawHandler(p.HybridSessions, p.Relations, p.Sender);
        yield return New<HybridSessionPokeHandler>(p.HybridSessions, p.Sender, p.Relations);
        yield return new HybridSessionMovePeerHandler(p.HybridSessions, p.Permissions, p.Sender);
    }

    /// <summary>Messages, history, read states and typing.</summary>
    private IEnumerable<IMessageHandler> ChatHandlers(Parts p)
    {
        yield return New<SendMessageHandler>(p.ChatSessions, p.Sender, p.UserManager);
        yield return new ForwardMessageHandler(p.ChatSessions, p.Permissions, p.Sender);
        yield return New<SetMessageReactionHandler>(p.ChatSessions, p.Sender);
        yield return New<EditTextMessageHandler>(p.ChatSessions, p.Sender);
        yield return new DeleteTextMessageHandler(p.ChatSessions, p.Sender, p.Permissions);
        yield return New<ChatSessionMessageHandler>(p.ChatSessions, p.Sender);
        yield return New<ChatSessionHistoryPageHandler>(p.ChatSessions, p.Sender);
        yield return New<ChatSessionChangesHandler>(p.ChatSessions, p.Sender);
        yield return new SetMessagePinnedHandler(p.ChatSessions, p.Sender);
        yield return new ChatPinnedMessagesHandler(p.ChatSessions, p.Sender);
        yield return new ChatHistoryWindowHandler(p.ChatSessions, p.Sender);
        yield return new ChatReadStatesHandler(p.ReadService, p.Sender);
        yield return new ChatMarkReadHandler(p.ReadService, p.Sender);
        yield return new ChatMessageReadersHandler(p.ReadService, p.Sender);
        yield return new ChatTypingHandler(p.ChatSessions, p.UserManager, p.Relations, p.Visibility, p.Sender);
    }

    /// <summary>Users, contacts and blocks, reports, bots, bans and push tokens.</summary>
    private IEnumerable<IMessageHandler> UserHandlers(Parts p)
    {
        yield return new SessionInfoHandler(p.Visibility, p.SessionLayout, p.Sender, p.HybridSessions);
        yield return New<UserActionHandler>(p.Sender, p.UserManager, p.Logger);
        yield return new UserSearchHandler(p.Sender, p.UserManager);
        yield return new UserListHandler(p.Sender, p.UserManager);
        yield return new UserRelationsHandler(p.Relations, p.UserManager, p.Sender);
        yield return new SetContactHandler(p.Relations, p.UserManager, p.Sender);
        yield return new SetBlockedHandler(p.Relations, p.UserManager, p.ReadService, p.HybridSessions, p.Sender);
        yield return new ReportMessageHandler(p.Reports, p.Sender);
        yield return new ReportUserHandler(p.Reports, p.Sender);
        yield return new ReportsHandler(p.Reports, p.Sender);
        yield return new SetReportClosedHandler(p.Reports, p.Sender);
        yield return new DeleteReportedMessageHandler(p.Reports, p.Sender);
        yield return New<ChangeUserNameHandler>(p.Sender, p.UserManager, p.Logger);
        yield return new SetAvatarHandler(p.Logger, p.Sender, p.UserManager, p.Media);
        yield return new SetUserStatusHandler(p.Logger, p.Sender, p.UserManager);
        yield return new SetIdleHandler(p.Logger, p.Sender, p.UserManager);
        yield return new FreezeHandler(p.Sender, p.UserManager, p.Moderation);
        yield return new BansHandler(p.Sender, p.Moderation);
        yield return new RevokeBanHandler(p.Sender, p.Moderation);
        yield return new BanHandler(p.Sender, p.UserManager, p.Moderation);
        yield return new DeleteUserHandler(p.Logger, p.Sender, RemovalOf(p), p.Connections);
        var botLoginCodes = new BotLoginCodes(p.Id,
            Get<IUserLoginCodeRepository>(), p.Time);
        yield return new BotsHandler(p.Sender, p.UserManager);
        yield return new CreateBotHandler(p.Logger, p.Sender, p.UserManager, botLoginCodes);
        yield return new BotLoginCodeHandler(p.Logger, p.Sender, p.UserManager, p.Devices, botLoginCodes);
        yield return new DeleteBotHandler(p.Logger, p.Sender, p.UserManager, RemovalOf(p), p.Connections);
        yield return New<RegisterPushTokenHandler>(p.Logger, p.Sender, p.Id,
            p.PushSender);
        yield return New<UnregisterPushTokenHandler>(p.Logger, p.Sender, p.Id);
    }

    /// <summary>Media tokens, settings, roles, heartbeat and coordinator info.</summary>
    private IEnumerable<IMessageHandler> CoordinatorHandlers(Parts p)
    {
        yield return new MediaTokenHandler(p.Sender, p.Media);
        yield return New<CoordinatorSettingsHandler>(p.Sender, p.Id);
        yield return New<CoordinatorUpdateSettingsHandler>(p.Logger, p.Sender, p.Id);
        yield return new CoordinatorRolesHandler(p.Sender, p.Permissions);
        yield return new CreateRoleHandler(p.Sender, p.Roles);
        yield return new UpdateRoleHandler(p.Sender, p.Roles);
        yield return new DeleteRoleHandler(p.Sender, p.Roles);
        yield return new ReorderRolesHandler(p.Sender, p.Roles);
        yield return new AssignRoleHandler(p.Sender, p.Roles);
        yield return new UnassignRoleHandler(p.Sender, p.Roles);
        yield return New<HeartbeatActionHandler>(p.Heartbeat, p.Sender);
        yield return New<CoordinatorInfoActionHandler>(p.Logger, p.Context, p.Sender, p.UserManager);
    }
}
