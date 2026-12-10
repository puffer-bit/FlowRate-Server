using Server.Core.Models.Coordinator;
using Server.Infrastructure.Coordinator.Connection.Gateway;
using Server.Infrastructure.Coordinator.WebClient;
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

/// <summary>
/// Builds a coordinator: one set of its own services over the shared ones of the server. The order matters where
/// one service reads another, and the <c>Watch</c> calls wire the events between them once all exist.
/// </summary>
public partial class CoordinatorInstanceFactory(IServiceProvider provider) : ICoordinatorInstanceFactory
{
    public ICoordinatorInstance CreateCoordinatorInstance(string serverVersion, CoordinatorInstanceModel model)
    {
        var id = model.Id;
        var loggerFactory = Get<ILoggerFactory>();
        var logger = loggerFactory.CreateLogger($"Coordinator {id}");
        var time = Get<TimeProvider>();

        // Connections and the messages to them
        IConnectionsContext connectionsContext = New<ConnectionsContext>();
        IMessageSender messageSender = New<MessageSender>(logger, connectionsContext);
        var panelEvents = new CoordinatorPanelEvents(id, Get<IPanelNotifier>());
        // Made first: the services below read the settings live from it, such as the proxy on every request
        ICoordinatorInstanceContext context = New<CoordinatorInstanceContext>(serverVersion, model);

        // Push, read states, link previews and the events between them
        var pushSender = Get<IPushSenderFactory>().Create(() => context.Model.Proxy);
        var pushNotifier = New<PushNotifier>(logger, id, pushSender);
        var readService = New<ChatReadService>(logger, messageSender);
        var visibility = new SessionVisibility(messageSender);
        // Beside the uploads, not among them: the upload store manages the files of its own directory
        var mediaDirectory = Get<IOptions<StorageOptions>>().Value.MediaDirectory;
        var linkPreviews = New<LinkPreviewService>(logger,
            new LinkPreviewFetcher(logger, () => context.Model.Proxy.ToRouteOptions(ProxyService.LinkPreviews)),
            new LinkPreviewImageStore(Path.Combine(mediaDirectory, id + "-link-previews")),
            id,
            new Func<bool>(() => context.Model.AreLinkPreviewsEnabled));
        var chatCalls = new ChatCallsRelay();
        ICoordinatorEventBus eventBus = new CoordinatorEventBus(logger,
            [new ChatSessionNotifier(messageSender, visibility), new HybridSessionNotifier(messageSender, visibility),
                panelEvents, pushNotifier, readService, linkPreviews, chatCalls]);

        // Sessions, users and media
        IMessageParser messageParser = New<MessageParser>(logger);
        var rateLimits = new RequestRateLimits(model.RateLimits);
        var mediaStorage = new TusDiskMediaStorage(Path.Combine(mediaDirectory, id));
        var sfuPool = New<CoordinatorSfuPool>(model.SfuNodeIds);
        IChatSessionManager chatSessionManager = New<ChatSessionManager>(logger, eventBus, mediaStorage, id,
            new Func<CoordinatorMediaSettings>(() => context.Model.Media));
        IUserManager userManager = New<UserManager>(id, logger, New<UserManagerContext>(), context, connectionsContext);
        var mediaService = New<MediaService>(logger, mediaStorage, chatSessionManager, model.Uploads, model.Media, id,
            userManager);
        readService.Watch(chatSessionManager, visibility);
        linkPreviews.Watch(chatSessionManager);
        var pushReplyService = New<PushReplyService>(logger, userManager, chatSessionManager, readService, rateLimits,
            id);
        var gatewayLogger = loggerFactory.CreateLogger($"Coordinator {id} Gateway");
        var gatewayService = New<GatewayService>(gatewayLogger, messageParser, id, model.Ip, model.Port,
            new MediaHttpEndpoints(gatewayLogger, mediaService, mediaStorage, linkPreviews), rateLimits,
            new PushHttpEndpoints(pushReplyService),
            new WebClientHttpEndpoints(Get<WebClientFiles>(), () => context.Model.IsWebClientEnabled,
                () => context.Model.Port));
        var hybridSessionManager = New<HybridSessionManager>(logger, eventBus, sfuPool, id);
        var sessionLayout = New<SessionLayoutService>(logger, messageSender, id);
        ISessionManager sessionManager = New<SessionManager>(chatSessionManager, hybridSessionManager, sessionLayout,
            id);
        // The roles and the users' security are this coordinator's own: the panel changes them through it
        var roleService = New<RoleService>(logger, id);
        var roles = New<CoordinatorRoles>(logger, roleService, userManager, messageSender);
        var userSecurity = New<UserSecurityService>(id, new Func<string>(() => context.Model.Name), logger);

        // Events between them
        panelEvents.Watch(userManager);
        panelEvents.Watch(roleService);
        pushNotifier.Watch(userManager, chatSessionManager, roles);
        chatSessionManager.WatchUsers(userManager);
        visibility.Watch(roles, sessionManager, userManager);
        hybridSessionManager.WatchPermissions(roles, visibility);
        chatCalls.Attach(hybridSessionManager);
        hybridSessionManager.ConfigureCalls(chatSessionManager, userManager, messageSender, connectionsContext, time,
            pushNotifier.NotifyCallAsync);
        mediaService.Watch(roles);
        pushReplyService.Watch(roles);
        pushReplyService.WatchCalls(hybridSessionManager);

        // Connections, logins and moderation
        IAuthenticator authenticator = New<Authenticator>(logger, context);
        IHeartbeatManager heartbeatManager = New<HeartbeatManager>(logger, connectionsContext,
            new HeartbeatSettings(model.Heartbeat.Interval, model.Heartbeat.Timeout));
        IConnectionManager connectionManager = New<ConnectionManager>(logger, connectionsContext, heartbeatManager,
            new ClientConnectionFactory(rateLimits));
        var moderation = new ModerationService(id, Get<IBanRepository>(), Get<IUserRepository>(),
            userManager, connectionManager, hybridSessionManager, roles, time, logger);
        gatewayService.CheckAddress = async address =>
        {
            if (!context.Model.AccessList.IsAllowed(address)) return "This IP address is not allowed.";
            return (await moderation.CheckAddressAsync(address))?.Reason;
        };
        var userSessions = new UserSessions(Get<IUserSessionRepository>(), connectionManager, id, time, logger);
        var loginCodes = new LoginCodeIssuer(Get<IUserLoginCodeRepository>(), id, time);

        // Requests
        var parts = new Parts(id, logger, time, context, messageSender, connectionManager, heartbeatManager,
            authenticator, userManager, sessionManager, sessionLayout, chatSessionManager, hybridSessionManager,
            mediaService, readService, roles, visibility, moderation, userSessions, pushSender, roleService,
            userSecurity);
        var chatViewers = new ChatViewersHandler(chatSessionManager, userManager, roles, messageSender,
            connectionManager, visibility, logger);
        var handlers = CreateMessageHandlers(parts).Append(chatViewers)
            .Append(new ChatLinkPreviewHandler(chatSessionManager, linkPreviews, messageSender, logger));
        IMessageRouter messageRouter = New<MessageRouter>(logger, handlers, connectionManager, rateLimits,
            new RequestAuthorizer(roles, hybridSessionManager, sessionManager,
                userId => userManager.TryGetConnectedUser(userId, out var sender) && sender!.IsBot));
        var settingsApplier = new CoordinatorSettingsApplier(logger, context, heartbeatManager,
            sfuPool, messageSender, userManager, rateLimits, mediaService, connectionManager);

        return New<CoordinatorInstance>(
            context,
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
            linkPreviews,
            userSessions,
            userSecurity,
            loginCodes);
    }

    private T Get<T>() where T : notnull => provider.GetRequiredService<T>();

    private T New<T>(params object[] parameters) => ActivatorUtilities.CreateInstance<T>(provider, parameters);
}
