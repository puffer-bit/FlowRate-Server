using Server.Application.Coordinator.Authentication;
using Server.Application.Coordinator.Moderation;
using Server.Application.Coordinator.Roles;
using Server.Core.Models.Roles;
using Shared.Enums;
using Shared.Models.DataTransferObjects;
using Shared.Models.Requests.Coordinator;

namespace Server.Application.Orchestrator.Control;

/// <summary>
/// What the control panel reads and changes in a coordinator. Only a running coordinator changes anything, itself, so
/// its connected users see the change at once; a stopped one is only read, from the database. Changes while it is
/// stopped wait for a maintenance mode.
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
    /// <summary>
    /// Removes a device of the user; a connected one is disconnected. False when there is no such device, null while
    /// the coordinator is stopped.
    /// </summary>
    Task<bool?> RemoveDeviceAsync(string coordinatorId, int userId, Guid deviceId);
    /// <summary>
    /// Deletes the account of a user for good, as the client does, and disconnects it; the messages stay. Only a running
    /// coordinator deletes.
    /// </summary>
    Task<ControlResult> DeleteUserAsync(string coordinatorId, int userId);
    /// <summary>A new one-time login code for the user; null while the coordinator is stopped.</summary>
    Task<IssuedLoginCode?> IssueLoginCodeAsync(string coordinatorId, int userId);

    /// <summary>The roles, lowest first: those of the running coordinator, else as the database has them.</summary>
    Task<IReadOnlyList<RoleModel>> GetRolesAsync(string coordinatorId, CancellationToken ct = default);
    /// <summary>Changes the roles and who has them; null while the coordinator is stopped.</summary>
    IRoleService? RolesOf(string coordinatorId);

    /// <summary>What the user has set up to log in with; null when the coordinator has no such user.</summary>
    Task<UserSecurityOverview?> GetUserSecurityAsync(string coordinatorId, int userId, CancellationToken ct = default);
    /// <summary>Changes passwords, one-time codes and passkeys; null while the coordinator is stopped.</summary>
    IUserSecurityService? UserSecurityOf(string coordinatorId);

    /// <summary>Lists and changes the reports of the users; null while the coordinator is stopped.</summary>
    ReportService? ReportsOf(string coordinatorId);
}

/// <summary>What a change came to: refused because the coordinator is not running, or its error if it has one.</summary>
public readonly record struct ControlResult(bool IsRunning, ErrorCode? Error = null)
{
    public static ControlResult NotRunning => new(false);
}
