using Server.Core.Enums;
using Server.Core.Models.Coordinator;
using Server.Application.Coordinator.Events;
using Server.Application.Coordinator.Sessions.Hybrid;
using Server.Application.Coordinator.Snapshots;

namespace Server.Application.Coordinator;

public interface ICoordinatorInstance : IDisposable
{
    ICoordinatorInstanceContext Context { get; }
    CoordinatorState State { get; }
    TimeSpan UpTime => Context.UpTime;

    int ConnectedUsersCount { get; }
    int ActiveSessionsCount { get; }

    /// <summary>Loads the sessions and opens the gateway for clients.</summary>
    Task StartAsync();
    /// <param name="notice">What the connected users are told; a restart when not given.</param>
    Task CloseAsync(Shared.Models.Notifications.Heartbeat.ServerRestartNotification? notice = null);

    /// <summary>Sends a message to every connected user.</summary>
    void Broadcast(Shared.Models.BaseMessage message) { }

    /// <summary>
    /// Applies changed settings without a restart and tells the connected users. The listening endpoint is not
    /// changed: the orchestrator restarts the coordinator for that.
    /// </summary>
    void ApplySettings(CoordinatorInstanceModel model);

    CoordinatorSnapshot GetSnapshot();

    // For the control panel, through Orchestrator.Control.ICoordinatorControl

    /// <summary>The active bans.</summary>
    Task<List<Shared.Models.DataTransferObjects.BanDTO>> ListBansAsync();
    /// <summary>Bans the user or address and disconnects whoever it covers.</summary>
    Task<Shared.Enums.ErrorCode?> BanAsync(int actorId, Shared.Models.Requests.Coordinator.CoordinatorBanRequest request);
    Task<Shared.Enums.ErrorCode?> RevokeBanAsync(int actorId, Guid banId);
    /// <summary>The devices of the user that are connected now.</summary>
    Task<IReadOnlySet<Guid>> GetOnlineDevicesAsync(int userId);
    /// <summary>Removes a device of the user; a connected one is disconnected. False when there is no such device.</summary>
    Task<bool> EndDeviceAsync(int userId, Guid deviceId);
}
