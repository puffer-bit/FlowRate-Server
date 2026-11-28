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
using Server.Application.Orchestrator.Security;
using Server.Application.Coordinator.Moderation;
using Server.Application.Coordinator.Handlers.Users.Devices;
using Server.Core.Models.Moderation;
using Server.Application.Coordinator.LinkPreviews;
using Server.Infrastructure.Coordinator.LinkPreviews;
using Server.Infrastructure.Networking;



namespace Server.Asp.Factories;

public class CoordinatorInstanceFactory : ICoordinatorInstanceFactory
{
    private readonly IServiceProvider _provider;

    public CoordinatorInstanceFactory(IServiceProvider provider)
    {
        _provider = provider;
    }

    public ICoordinatorInstance CreateCoordinatorInstance(string serverVersion,
        CoordinatorInstanceModel coordinatorInstanceModel)
    {
        var loggerFactory = _provider.GetRequiredService<ILoggerFactory>();
        var logger = loggerFactory.CreateLogger(
            $"Coordinator {coordinatorInstanceModel.Id}");
        
        var connectionsContext = CreateConnectionsContext();
        var messageSender = CreateMessageSender(logger, connectionsContext);
        var panelEvents = new CoordinatorPanelEvents(coordinatorInstanceModel.Id, _provider.GetRequiredService<IPanelNotifier>());
        // Made first: the services below read the settings live from it, such as the proxy on every request
        var coordinatorInstanceContext =
            CreateCoordinatorInstanceContext(serverVersion, coordinatorInstanceModel);
        var pushSender = _provider.GetRequiredService<IPushSenderFactory>()
            .Create(() => coordinatorInstanceContext.Model.Proxy);
        var pushNotifier = ActivatorUtilities.CreateInstance<PushNotifier>(_provider, logger, coordinatorInstanceModel.Id,
            pushSender);
        var readService = ActivatorUtilities.CreateInstance<ChatReadService>(_provider, logger, messageSender);
        var visibility = new SessionVisibility(messageSender);
        // Beside the uploads, not among them: the upload store manages the files of its own directory
        var mediaDirectory = _provider.GetRequiredService<IOptions<StorageOptions>>().Value.MediaDirectory;
        var linkPreviews = ActivatorUtilities.CreateInstance<LinkPreviewService>(_provider, logger,
            new LinkPreviewFetcher(logger,
                () => coordinatorInstanceContext.Model.Proxy.ToRouteOptions(ProxyService.LinkPreviews)),
            new LinkPreviewImageStore(Path.Combine(mediaDirectory, coordinatorInstanceModel.Id + "-link-previews")),
            coordinatorInstanceModel.Id,
            new Func<bool>(() => coordinatorInstanceContext.Model.AreLinkPreviewsEnabled));
        var chatCalls = new ChatCallsRelay();
        var coordinatorEventBus = CreateEventBus(logger, messageSender, visibility, panelEvents, pushNotifier,
            readService, linkPreviews, chatCalls);

        var messageParser = CreateMessageParser(logger);
        var rateLimits = new RequestRateLimits(coordinatorInstanceModel.RateLimits);
        var mediaStorage = new TusDiskMediaStorage(Path.Combine(mediaDirectory, coordinatorInstanceModel.Id));
        var sfuPool = CreateSfuPool(coordinatorInstanceModel);
        var chatSessionManager = CreateChatSessionManager(logger, coordinatorInstanceModel.Id, coordinatorEventBus, mediaStorage,
            () => coordinatorInstanceContext.Model.Media);
        var userManager = CreateUserManager(logger, coordinatorInstanceModel.Id, coordinatorInstanceContext,
            connectionsContext);
        var mediaService = ActivatorUtilities.CreateInstance<MediaService>(_provider, logger, mediaStorage,
            chatSessionManager, coordinatorInstanceModel.Uploads, coordinatorInstanceModel.Media, coordinatorInstanceModel.Id,
            userManager);
        readService.Watch(chatSessionManager);
        linkPreviews.Watch(chatSessionManager);
        var pushReplyService = ActivatorUtilities.CreateInstance<PushReplyService>(_provider, logger, userManager,
            chatSessionManager, readService, rateLimits, coordinatorInstanceModel.Id);
        var gatewayLogger = loggerFactory.CreateLogger($"Coordinator {coordinatorInstanceModel.Id} Gateway");
        var gatewayService = CreateGatewayService(gatewayLogger, coordinatorInstanceModel, messageParser,
            new MediaHttpEndpoints(gatewayLogger, mediaService, mediaStorage, linkPreviews), new PushHttpEndpoints(pushReplyService),
            rateLimits);
        var hybridSessionManager = CreateHybridSessionManager(logger, coordinatorInstanceModel.Id, coordinatorEventBus, sfuPool);
        var sessionLayout = ActivatorUtilities.CreateInstance<SessionLayoutService>(_provider, logger, messageSender,
            coordinatorInstanceModel.Id);
        var sessionManager = CreateSessionManager(chatSessionManager, hybridSessionManager, sessionLayout,
            coordinatorInstanceModel.Id);
        var roles = ActivatorUtilities.CreateInstance<CoordinatorRoles>(_provider, logger, userManager, messageSender,
            coordinatorInstanceModel.Id);
        panelEvents.Watch(userManager);
        pushNotifier.Watch(userManager, chatSessionManager, roles);
        visibility.Watch(roles, sessionManager, userManager);
        hybridSessionManager.WatchPermissions(roles, visibility);
        chatCalls.Attach(hybridSessionManager);
        hybridSessionManager.ConfigureCalls(chatSessionManager, userManager, messageSender, connectionsContext, _provider.GetRequiredService<TimeProvider>(), pushNotifier.NotifyCallAsync);
        mediaService.Watch(roles);
        pushReplyService.Watch(roles);
        pushReplyService.WatchCalls(hybridSessionManager);
        var authenticator = CreateAuthenticator(logger, coordinatorInstanceContext);
        var heartbeatManager = CreateHeartbeatManager(logger, connectionsContext, new HeartbeatSettings(
            coordinatorInstanceModel.Heartbeat.Interval,
            coordinatorInstanceModel.Heartbeat.Timeout));
        var connectionManager = CreateConnectionManager(logger, connectionsContext, heartbeatManager,
            new ClientConnectionFactory(rateLimits));

        var moderation = new ModerationService(coordinatorInstanceModel.Id,
            _provider.GetRequiredService<IBanRepository>(), _provider.GetRequiredService<IUserRepository>(),
            userManager, connectionManager, hybridSessionManager, roles, _provider.GetRequiredService<TimeProvider>(), logger);
        gatewayService.CheckAddress = async address =>
        {
            if (!coordinatorInstanceContext.Model.AccessList.IsAllowed(address)) return "This IP address is not allowed.";
            return (await moderation.CheckAddressAsync(address))?.Reason;
        };

        var userSessions = new UserSessions(_provider.GetRequiredService<IUserSessionRepository>(), connectionManager,
            coordinatorInstanceModel.Id, _provider.GetRequiredService<TimeProvider>(), logger);
        var chatViewers = new ChatViewersHandler(chatSessionManager, userManager, roles, messageSender,
            connectionManager, visibility, logger);
        var messagesHandlers = CreateMessageHandlers(logger, 
            coordinatorInstanceContext, coordinatorInstanceModel.Id, userManager, sessionManager, sessionLayout,
            chatSessionManager, hybridSessionManager, messageSender, heartbeatManager, connectionManager, authenticator,
            mediaService, readService, roles, visibility, moderation, userSessions, pushSender).Append(chatViewers)
            .Append(new ChatLinkPreviewHandler(chatSessionManager, linkPreviews, messageSender, logger));
        
        var messageRouter = CreateMessageRouter(logger, messagesHandlers, connectionManager, rateLimits,
            new RequestAuthorizer(roles, hybridSessionManager, sessionManager,
                userId => userManager.TryGetConnectedUser(userId, out var sender) && sender!.IsBot));
        var settingsApplier = new CoordinatorSettingsApplier(logger, coordinatorInstanceContext, heartbeatManager,
            sfuPool, messageSender, userManager, rateLimits, mediaService, connectionManager);
        
        var coordinatorInstance = ActivatorUtilities.CreateInstance<CoordinatorInstance>(_provider, 
            coordinatorInstanceContext,
            logger,
            sessionManager,
            hybridSessionManager,
            userManager,
            messageSender,
            messageRouter,
            gatewayService,
            connectionManager,
            heartbeatManager,
            pushNotifier,
            mediaService,
            settingsApplier,
            roles,
            chatViewers,
            moderation,
            linkPreviews);
        coordinatorInstance.Devices = userSessions;

        return coordinatorInstance;
    }
    
#pragma warning disable CA1859
    private ICoordinatorInstanceContext CreateCoordinatorInstanceContext(string serverVersion, CoordinatorInstanceModel coordinatorInstanceModel) =>
        ActivatorUtilities.CreateInstance<CoordinatorInstanceContext>(_provider, serverVersion, coordinatorInstanceModel);

    private IConnectionManager CreateConnectionManager(ILogger logger, IConnectionsContext connectionsContext,
        IHeartbeatManager heartbeatManager, IClientConnectionFactory clientConnectionFactory) =>
        ActivatorUtilities.CreateInstance<ConnectionManager>(_provider, logger, connectionsContext, heartbeatManager,
            clientConnectionFactory);
    private IConnectionsContext CreateConnectionsContext() =>
        ActivatorUtilities.CreateInstance<ConnectionsContext>(_provider);

    private IAuthenticator CreateAuthenticator(ILogger logger, ICoordinatorInstanceContext coordinatorInstanceContext) =>
        ActivatorUtilities.CreateInstance<Authenticator>(_provider, logger, coordinatorInstanceContext);
    
    private GatewayService CreateGatewayService(ILogger logger, CoordinatorInstanceModel coordinatorInstanceModel,
        IMessageParser parser, IMediaHttpEndpoints mediaEndpoints, IPushHttpEndpoints pushEndpoints,
        RequestRateLimits rateLimits) =>
        ActivatorUtilities.CreateInstance<GatewayService>(
            _provider, 
            logger,
            parser,
            coordinatorInstanceModel.Id, 
            coordinatorInstanceModel.Ip, 
            coordinatorInstanceModel.Port,
            mediaEndpoints,
            rateLimits,
            pushEndpoints);

    private IUserManager CreateUserManager(ILogger logger, string coordinatorInstanceId,
        ICoordinatorInstanceContext coordinatorInstanceContext, IConnectionsContext connectionsContext) =>
        ActivatorUtilities.CreateInstance<UserManager>(_provider, coordinatorInstanceId, logger, CreateUserManagerContext(),
            coordinatorInstanceContext, connectionsContext);
    private IUserManagerContext CreateUserManagerContext() =>
        ActivatorUtilities.CreateInstance<UserManagerContext>(_provider);

    private ISessionManager CreateSessionManager(IChatSessionManager chatSessionManager,
        IHybridSessionManager hybridSessionManager, ISessionLayoutService sessionLayout, string coordinatorInstanceId) =>
        ActivatorUtilities.CreateInstance<SessionManager>(_provider, chatSessionManager, hybridSessionManager,
            sessionLayout, coordinatorInstanceId);

    private IChatSessionManager CreateChatSessionManager(ILogger logger, string coordinatorInstanceId,
        ICoordinatorEventBus coordinatorEventBus, IMediaStorage mediaStorage,
        Func<CoordinatorMediaSettings> mediaSettings) =>
        ActivatorUtilities.CreateInstance<ChatSessionManager>(_provider, logger, coordinatorEventBus, mediaStorage,
            coordinatorInstanceId, mediaSettings);

    private HybridSessionManager CreateHybridSessionManager(ILogger logger, string coordinatorInstanceId,
        ICoordinatorEventBus coordinatorEventBus, ISFUNodeSelector sfuPool) =>
        ActivatorUtilities.CreateInstance<HybridSessionManager>(_provider, logger, coordinatorEventBus, sfuPool,
            coordinatorInstanceId);

    private CoordinatorSfuPool CreateSfuPool(CoordinatorInstanceModel coordinatorInstanceModel) =>
        ActivatorUtilities.CreateInstance<CoordinatorSfuPool>(_provider, coordinatorInstanceModel.SfuNodeIds);

    private IMessageSender CreateMessageSender(ILogger logger, IConnectionsContext connectionsContext) =>
        ActivatorUtilities.CreateInstance<MessageSender>(_provider, logger, connectionsContext);
    
    private IMessageParser CreateMessageParser(ILogger logger) =>
        ActivatorUtilities.CreateInstance<MessageParser>(_provider, logger);
        
    private IMessageRouter CreateMessageRouter(ILogger logger, IEnumerable<IMessageHandler> handlers,
        IConnectionManager connectionManager, RequestRateLimits limits, RequestAuthorizer authorizer) =>
        ActivatorUtilities.CreateInstance<MessageRouter>(_provider, logger, handlers, connectionManager, limits,
            authorizer);
    
    private IHeartbeatManager CreateHeartbeatManager(ILogger logger, IConnectionsContext connectionsContext,
        HeartbeatSettings settings) =>
        ActivatorUtilities.CreateInstance<HeartbeatManager>(_provider, logger, connectionsContext, settings);
    
    private static ICoordinatorEventBus CreateEventBus(ILogger logger, IMessageSender messageSender,
        SessionVisibility visibility, CoordinatorPanelEvents panelEvents, PushNotifier pushNotifier,
        ChatReadService readService, LinkPreviewService linkPreviews, ChatCallsRelay chatCalls) =>
        new CoordinatorEventBus(logger,
            [new ChatSessionNotifier(messageSender, visibility), new HybridSessionNotifier(messageSender, visibility),
                panelEvents, pushNotifier, readService, linkPreviews, chatCalls]);
    
    private IEnumerable<IMessageHandler> CreateMessageHandlers(
        ILogger logger,
        ICoordinatorInstanceContext coordinatorInstanceContext,
        string coordinatorInstanceId,
        IUserManager userManager,
        ISessionManager sessionManager,
        ISessionLayoutService sessionLayout,
        IChatSessionManager chatSessionManager,
        IHybridSessionManager hybridSessionManager,
        IMessageSender messageSender,
        IHeartbeatManager heartbeatManager,
        IConnectionManager connectionManager,
        IAuthenticator authenticator,
        IMediaService mediaService,
        ChatReadService readService,
        ICoordinatorPermissions permissions,
        SessionVisibility visibility, ModerationService moderation, UserSessions userSessions,
        IPushSender pushSender)
    {
        var loginNonces = new LoginNonces(_provider.GetRequiredService<TimeProvider>());
        var timeProvider = _provider.GetRequiredService<TimeProvider>();
        var users = _provider.GetRequiredService<IUserRepository>();
        var userLogin = new UserLogin(userManager, userSessions, moderation);
        var pendingLogins = new PendingLogins(timeProvider);
        var deviceLinks = new DeviceLinks(timeProvider);
        var loginReplies = new LoginReplies(messageSender, connectionManager);
        var secondStage = new SecondStageAuthentication(logger, loginReplies, userLogin, pendingLogins, users);
        yield return new LoginChallengeHandler(loginReplies, loginNonces, coordinatorInstanceId);
        yield return new LoginHandler(logger, loginReplies, authenticator, userLogin, loginNonces, pendingLogins, users,
            _provider.GetRequiredService<IUserLoginCodeRepository>(), coordinatorInstanceId, timeProvider);
        yield return new LoginProofHandler(authenticator, secondStage);
        yield return new LoginPasskeyHandler(authenticator, secondStage);
        yield return new DeviceLinkStartHandler(loginReplies, authenticator, userLogin, deviceLinks);
        yield return new AccountDevicesHandler(messageSender, connectionManager, userSessions);
        yield return new AccountDeviceRevokeHandler(messageSender, connectionManager, userSessions);
        yield return new LogoutHandler(messageSender, connectionManager, userSessions);
        yield return new DeviceLinkInfoHandler(messageSender, deviceLinks);
        yield return new DeviceLinkApproveHandler(messageSender, connectionManager, deviceLinks, userLogin);

        var securityReplies = new UserSecurityReplies(_provider.GetRequiredService<IUserSecurityService>(),
            coordinatorInstanceId);
        yield return new UserSecurityInfoHandler(messageSender, securityReplies);
        yield return new UserSetPasswordHandler(messageSender, securityReplies);
        yield return new UserTwoFactorSetupHandler(messageSender, securityReplies);
        yield return new UserTwoFactorEnableHandler(messageSender, securityReplies);
        yield return new UserTwoFactorDisableHandler(messageSender, securityReplies);
        yield return new UserPasskeyOptionsHandler(messageSender, securityReplies);
        yield return new UserPasskeyRegisterHandler(messageSender, securityReplies);
        yield return new UserPasskeyDeleteHandler(messageSender, securityReplies);
        yield return new UserRecoveryKeyResetHandler(messageSender, securityReplies, users);
        
        yield return ActivatorUtilities.CreateInstance<CreateSessionHandler>(_provider, sessionManager, messageSender, userManager);
        yield return ActivatorUtilities.CreateInstance<LeaveSessionHandler>(_provider, hybridSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<DeleteSessionHandler>(_provider, sessionManager, messageSender);
        yield return new ChangeGroupHandler(chatSessionManager, userManager, messageSender);
        yield return new LeaveGroupHandler(chatSessionManager, messageSender);
        yield return new SetGroupAvatarHandler(chatSessionManager, mediaService, messageSender);
        yield return new ChangeChatSessionSettingsHandler(chatSessionManager, messageSender);
        yield return new ChangeHybridSessionSettingsHandler(hybridSessionManager, messageSender);
        yield return new ChangeSessionPermissionsHandler(sessionManager, permissions, visibility, messageSender);
        yield return new CreateSessionCategoryHandler(sessionLayout, messageSender);
        yield return new RenameSessionCategoryHandler(sessionLayout, messageSender);
        yield return new DeleteSessionCategoryHandler(sessionLayout, messageSender);
        yield return new MoveSessionHandler(sessionLayout, messageSender);
        yield return new MoveSessionCategoryHandler(sessionLayout, messageSender);
        yield return ActivatorUtilities.CreateInstance<KickFromSessionHandler>(_provider, hybridSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<ApproveInSessionHandler>(_provider, hybridSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<RejectInSessionHandler>(_provider, hybridSessionManager, messageSender);
        
        yield return new Server.Application.Coordinator.Handlers.Chat.ChatCallHandler(hybridSessionManager, messageSender);
        yield return new HybridSessionJoinHandler(hybridSessionManager, messageSender, permissions);
        yield return ActivatorUtilities.CreateInstance<HybridSessionConnectHandler>(_provider, hybridSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<HybridSessionPeerListRequestHandler>(_provider, hybridSessionManager, messageSender, sessionManager);
        yield return ActivatorUtilities.CreateInstance<HybridSessionStartVideoShareHandler>(_provider, hybridSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<HybridSessionStopVideoShareHandler>(_provider, hybridSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<HybridSessionStartScreenShareHandler>(_provider, hybridSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<HybridSessionStopScreenShareHandler>(_provider, hybridSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<HybridSessionSetScreenShareWatchHandler>(_provider, hybridSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<HybridSessionResumeInboundsHandler>(_provider, hybridSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<HybridSessionStartVoiceShareHandler>(_provider, hybridSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<HybridSessionStopVoiceShareHandler>(_provider, hybridSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<HybridSessionSetMicrophoneMuteHandler>(_provider, hybridSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<HybridSessionSetSoundMuteHandler>(_provider, hybridSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<HybridSessionSetAfkHandler>(_provider, hybridSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<HybridSessionPokeHandler>(_provider, hybridSessionManager, messageSender);
        yield return new HybridSessionMovePeerHandler(hybridSessionManager, permissions, messageSender);
        
        yield return ActivatorUtilities.CreateInstance<SendMessageHandler>(_provider, chatSessionManager, messageSender, userManager);
        yield return ActivatorUtilities.CreateInstance<SetMessageReactionHandler>(_provider, chatSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<EditTextMessageHandler>(_provider, chatSessionManager, messageSender);
        yield return new DeleteTextMessageHandler(chatSessionManager, messageSender, permissions);
        yield return ActivatorUtilities.CreateInstance<ChatSessionMessageHandler>(_provider, chatSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<ChatSessionHistoryPageHandler>(_provider, chatSessionManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<ChatSessionChangesHandler>(_provider, chatSessionManager, messageSender);
        yield return new SetMessagePinnedHandler(chatSessionManager, messageSender);
        yield return new ChatPinnedMessagesHandler(chatSessionManager, messageSender);
        yield return new ChatHistoryWindowHandler(chatSessionManager, messageSender);
        yield return new ChatReadStatesHandler(readService, messageSender);
        yield return new ChatMarkReadHandler(readService, messageSender);
        yield return new ChatMessageReadersHandler(readService, messageSender);
        yield return new ChatTypingHandler(chatSessionManager, userManager, visibility, messageSender);

        yield return new SessionInfoHandler(visibility, sessionLayout, messageSender, hybridSessionManager);
        yield return ActivatorUtilities.CreateInstance<UserActionHandler>(_provider, messageSender, userManager, logger);
        yield return new UserSearchHandler(messageSender, userManager);
        yield return new UserListHandler(messageSender, userManager);
        yield return ActivatorUtilities.CreateInstance<ChangeUserNameHandler>(_provider, messageSender, userManager, logger);
        yield return new SetAvatarHandler(logger, messageSender, userManager, mediaService);
        yield return new SetUserStatusHandler(logger, messageSender, userManager);
        yield return new SetIdleHandler(logger, messageSender, userManager);
        yield return new SetUserStateHandler(messageSender, userManager, moderation);
        yield return new BansHandler(messageSender, moderation);
        yield return new RevokeBanHandler(messageSender, moderation);
        yield return new BanHandler(messageSender, userManager, moderation);
        yield return new DeleteUserHandler(logger, messageSender, userManager, connectionManager);
        var botLoginCodes = new BotLoginCodes(coordinatorInstanceId,
            _provider.GetRequiredService<IUserLoginCodeRepository>(), timeProvider);
        yield return new BotsHandler(messageSender, userManager);
        yield return new CreateBotHandler(logger, messageSender, userManager, botLoginCodes);
        yield return new BotLoginCodeHandler(logger, messageSender, userManager, userSessions, botLoginCodes);
        yield return new DeleteBotHandler(logger, messageSender, userManager, connectionManager);
        yield return ActivatorUtilities.CreateInstance<RegisterPushTokenHandler>(_provider, logger, messageSender, coordinatorInstanceId,
            pushSender);
        yield return ActivatorUtilities.CreateInstance<UnregisterPushTokenHandler>(_provider, logger, messageSender, coordinatorInstanceId);
        yield return new MediaTokenHandler(messageSender, mediaService);
        yield return ActivatorUtilities.CreateInstance<CoordinatorSettingsHandler>(_provider, messageSender, coordinatorInstanceId);
        yield return ActivatorUtilities.CreateInstance<CoordinatorUpdateSettingsHandler>(_provider, logger, messageSender, coordinatorInstanceId);
        yield return new CoordinatorRolesHandler(messageSender, permissions);
        yield return ActivatorUtilities.CreateInstance<CreateRoleHandler>(_provider, messageSender, coordinatorInstanceId);
        yield return ActivatorUtilities.CreateInstance<UpdateRoleHandler>(_provider, messageSender, coordinatorInstanceId);
        yield return ActivatorUtilities.CreateInstance<DeleteRoleHandler>(_provider, messageSender, coordinatorInstanceId);
        yield return ActivatorUtilities.CreateInstance<ReorderRolesHandler>(_provider, messageSender, coordinatorInstanceId);
        yield return ActivatorUtilities.CreateInstance<AssignRoleHandler>(_provider, messageSender, coordinatorInstanceId);
        yield return ActivatorUtilities.CreateInstance<UnassignRoleHandler>(_provider, messageSender, coordinatorInstanceId);
        yield return ActivatorUtilities.CreateInstance<HeartbeatActionHandler>(_provider, heartbeatManager, messageSender);
        yield return ActivatorUtilities.CreateInstance<CoordinatorInfoActionHandler>(_provider, logger, coordinatorInstanceContext, messageSender, userManager);
    }

#pragma warning restore CA1859
}
