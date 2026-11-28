using Shared.Enums;
using Shared.Models.DataTransferObjects;
using Shared.Models.Requests.Coordinator;

namespace Server.Application.Orchestrator.Control;

/// <summary>
/// What the control panel changes in a coordinator. A running coordinator does it itself, so its connected users see
/// the change at once; a stopped one is read from or changed in the database where that is safe without it.
/// </summary>
public interface ICoordinatorControl
{
    /// <summary>The active bans.</summary>
    Task<List<BanDTO>> GetBansAsync(string coordinatorId, CancellationToken ct = default);
    /// <summary>Only a running coordinator bans: it disconnects whoever the ban covers.</summary>
    Task<ControlResult> BanAsync(string coordinatorId, int actorId, CoordinatorBanRequest request);
    Task<ControlResult> RevokeBanAsync(string coordinatorId, int actorId, Guid banId);

    /// <summary>The devices of the user that are connected now; none while the coordinator is stopped.</summary>
    Task<IReadOnlySet<Guid>> GetOnlineDevicesAsync(string coordinatorId, int userId);
    /// <summary>Removes a device of the user; a connected one is disconnected. False when there is no such device.</summary>
    Task<bool> RemoveDeviceAsync(string coordinatorId, int userId, Guid deviceId, CancellationToken ct = default);
}

/// <summary>What a change came to: refused because the coordinator is not running, or its error if it has one.</summary>
public readonly record struct ControlResult(bool IsRunning, ErrorCode? Error = null)
{
    public static ControlResult NotRunning => new(false);
}
