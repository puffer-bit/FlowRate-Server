using Server.Application.Coordinator.Events;
using Server.Application.Coordinator.Roles;
using Server.Application.Coordinator.Users;

namespace Server.Asp.Web.Realtime;

/// <summary>Turns everything that changes what the panel shows for one coordinator into a change signal.</summary>
public sealed class CoordinatorPanelEvents :
    IEventHandler<HybridSessionUpdatedEvent>,
    IEventHandler<SessionsUpdatedEvent>
{
    private readonly string _coordinatorId;
    private readonly IPanelNotifier _notifier;

    public CoordinatorPanelEvents(string coordinatorId, IPanelNotifier notifier, IUserManager userManager,
        IRoleService roles)
    {
        _coordinatorId = coordinatorId;
        _notifier = notifier;

        userManager.UserConnected += _ => Notify();
        userManager.UserUpdated += _ => Notify();
        userManager.UserDisconnected += (_, _) => Notify();
        userManager.UserDeleted += _ => Notify();
        // Every saved change of the roles, from the panel or from a client
        roles.RolesChanged += _ => _notifier.NotifyCoordinatorRolesChanged(_coordinatorId);
    }

    public Task HandleAsync(HybridSessionUpdatedEvent evt, CancellationToken ct = default) => Notify();

    public Task HandleAsync(SessionsUpdatedEvent evt, CancellationToken ct = default) => Notify();

    private Task Notify()
    {
        _notifier.NotifyCoordinatorChanged(_coordinatorId);
        return Task.CompletedTask;
    }
}
