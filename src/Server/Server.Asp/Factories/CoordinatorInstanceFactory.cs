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
/// Builds a coordinator: one set of its own services over the shared ones of the server. Every service
/// gets what it uses in its constructor, so the order follows from that; only the event bus gets its handlers
/// afterwards, as they use the services that publish on it.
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
        // Made first: the services below read the settings live from it, such as the proxy on every request
        ICoordinatorInstanceContext context = New<CoordinatorInstanceContext>(serverVersion, model);

        var eventBus = new CoordinatorEventBus(logger);
        var rateLimits = new RequestRateLimits(model.RateLimits);

        // Users and roles. The roles and the users' security are this coordinator's own: the panel changes them
        // through it
        IUserManager userManager = New<UserManager>(id, logger, New<UserManagerContext>(), context, connectionsContext);
        var roleService = New<RoleService>(logger, id);
        var roles = New<CoordinatorRoles>(logger, roleService, userManager, messageSender);
        var userSecurity = New<UserSecurityService>(id, new Func<string>(() => context.Model.Name), logger);

        IUserRelations relations = New<UserRelations>(logger, userManager, id);

        // Sessions and who sees them
        var mediaDirectory = Get<IOptions<StorageOptions>>().Value.MediaDirectory;
        var mediaStorage = new TusDiskMediaStorage(Path.Combine(mediaDirectory, id));
        IChatSessionManager chatSessionManager = New<ChatSessionManager>(logger, eventBus, mediaStorage, userManager, relations, id,
            new Func<CoordinatorMediaSettings>(() => context.Model.Media));
        var pushSender = Get<IPushSenderFactory>().Create(() => context.Model.Proxy);
        var pushNotifier = New<PushNotifier>(logger, id, pushSender, userManager, relations, chatSessionManager, roles);
        var sfuPool = New<CoordinatorSfuPool>(model.SfuNodeIds);
        var hybridSessionManager = New<HybridSessionManager>(logger, eventBus, sfuPool, chatSessionManager, userManager,
            relations, messageSender, connectionsContext, time, new Func<CallPush, Task>(pushNotifier.NotifyCallAsync), id);
        var sessionLayout = New<SessionLayoutService>(logger, messageSender, id);
        ISessionManager sessionManager = New<SessionManager>(chatSessionManager, hybridSessionManager, sessionLayout,
            id);
        var visibility = new SessionVisibility(messageSender, roles, sessionManager, userManager);
        var hybridSessionAccess = new HybridSessionAccess(logger, hybridSessionManager, roles, visibility);

        // Read states, link previews and media
        var readService = New<ChatReadService>(logger, messageSender, chatSessionManager, visibility, relations);
        var linkPreviews = New<LinkPreviewService>(logger,
            new LinkPreviewFetcher(logger, () => context.Model.Proxy.ToRouteOptions(ProxyService.LinkPreviews)),
            // Beside the uploads, not among them: the upload store manages the files of its own directory
            new LinkPreviewImageStore(Path.Combine(mediaDirectory, id + "-link-previews")),
            chatSessionManager,
            id,
            new Func<bool>(() => context.Model.AreLinkPreviewsEnabled));
        var mediaService = New<MediaService>(logger, mediaStorage, chatSessionManager, userManager, roles,
            model.Uploads, model.Media, id);

        var reports = new ReportService(logger, Get<IReportRepository>(), Get<IMediaUploadRepository>(), mediaStorage,
            chatSessionManager, userManager, roles, messageSender, () => context.Model.Media, id, time);

        eventBus.Connect(
        [
            new ChatSessionNotifier(messageSender, visibility),
            new HybridSessionNotifier(messageSender, visibility),
            new CoordinatorPanelEvents(id, Get<IPanelNotifier>(), userManager, roleService),
            pushNotifier,
            readService,
            linkPreviews,
            reports,
            new ChatCallsRelay(hybridSessionManager)
        ]);

        // The gateway
        IMessageParser messageParser = New<MessageParser>(logger);
        var pushReplyService = New<PushReplyService>(logger, userManager, chatSessionManager, readService, roles,
            hybridSessionManager, rateLimits, id);
        var gatewayLogger = loggerFactory.CreateLogger($"Coordinator {id} Gateway");
        var gatewayService = New<GatewayService>(gatewayLogger, messageParser, id, model.Ip, model.Port,
            new MediaHttpEndpoints(gatewayLogger, mediaService, mediaStorage, linkPreviews, reports), rateLimits,
            new PushHttpEndpoints(pushReplyService),
            new WebClientHttpEndpoints(Get<WebClientFiles>(), () => context.Model.IsWebClientEnabled,
                () => context.Model.Port));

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
            userSecurity, relations, reports);
        var chatViewers = new ChatViewersHandler(chatSessionManager, userManager, roles, messageSender,
            connectionManager, visibility, logger);
        var handlers = CreateMessageHandlers(parts).Append(chatViewers)
            .Append(new ChatLinkPreviewHandler(chatSessionManager, linkPreviews, messageSender, logger));
        IMessageRouter messageRouter = New<MessageRouter>(logger, handlers, connectionManager, rateLimits,
            new RequestAuthorizer(roles, hybridSessionManager, sessionManager,
                userId => userManager.TryGetConnectedUser(userId, out var sender) && sender!.IsBot));
        var settingsApplier = new CoordinatorSettingsApplier(logger, context, heartbeatManager,
            sfuPool, messageSender, userManager, rateLimits, mediaService, connectionManager);

        return new CoordinatorInstance(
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
            loginCodes,
            hybridSessionAccess,
            relations,
            reports,
            RemovalOf(parts));
    }

    private T Get<T>() where T : notnull => provider.GetRequiredService<T>();

    private T New<T>(params object[] parameters) => ActivatorUtilities.CreateInstance<T>(provider, parameters);
}
