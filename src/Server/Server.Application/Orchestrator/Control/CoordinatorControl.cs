using Server.Application.Abstractions.Persistence;
using Server.Application.Abstractions.Security;
using Server.Application.Coordinator.Authentication;
using Server.Application.Coordinator.Moderation;
using Server.Application.Coordinator.Roles;
using Server.Application.Mappers;
using Server.Core.Models.Roles;
using Shared.Models.DataTransferObjects;
using Shared.Models.Requests.Coordinator;

namespace Server.Application.Orchestrator.Control;

public sealed class CoordinatorControl(
    IOrchestratorInstance orchestrator,
    IBanRepository bans,
    IRoleRepository roles,
    IUserRepository users,
    IUserSecurityDataRepository securityData,
    IUserPasskeyRepository passkeys,
    IPasskeyService passkeyService,
    TimeProvider time) : ICoordinatorControl
{
    public async Task<List<BanDTO>> GetBansAsync(string coordinatorId, CancellationToken ct = default)
    {
        if (orchestrator.GetCoordinator(coordinatorId) is { } running)
            return await running.ListBansAsync();

        var now = time.GetUtcNow();
        return (await bans.GetAsync(coordinatorId, ct)).Where(ban => ban.IsActive(now)).Select(ban => ban.ToDto())
            .ToList();
    }

    public async Task<ControlResult> BanAsync(string coordinatorId, int actorId, CoordinatorBanRequest request) =>
        orchestrator.GetCoordinator(coordinatorId) is { } running
            ? new(true, await running.BanAsync(actorId, request))
            : ControlResult.NotRunning;

    public async Task<ControlResult> RevokeBanAsync(string coordinatorId, int actorId, Guid banId) =>
        orchestrator.GetCoordinator(coordinatorId) is { } running
            ? new(true, await running.RevokeBanAsync(actorId, banId))
            : ControlResult.NotRunning;

    public async Task<IReadOnlySet<Guid>> GetOnlineDevicesAsync(string coordinatorId, int userId) =>
        orchestrator.GetCoordinator(coordinatorId) is { } running
            ? await running.GetOnlineDevicesAsync(userId)
            : new HashSet<Guid>();

    public async Task<bool?> RemoveDeviceAsync(string coordinatorId, int userId, Guid deviceId) =>
        orchestrator.GetCoordinator(coordinatorId) is { } running
            ? await running.EndDeviceAsync(userId, deviceId)
            : null;

    public async Task<ControlResult> DeleteUserAsync(string coordinatorId, int userId) =>
        orchestrator.GetCoordinator(coordinatorId) is { } running
            ? new(true, await running.DeleteUserAsync(userId))
            : ControlResult.NotRunning;

    public async Task<IssuedLoginCode?> IssueLoginCodeAsync(string coordinatorId, int userId) =>
        orchestrator.GetCoordinator(coordinatorId) is { } running
            ? await running.IssueLoginCodeAsync(userId)
            : null;

    public async Task<IReadOnlyList<RoleModel>> GetRolesAsync(string coordinatorId, CancellationToken ct = default) =>
        orchestrator.GetCoordinator(coordinatorId) is { } running
            ? (await running.Roles.LoadAsync(ct)).Roles
            : (await roles.GetByCoordinatorAsync(coordinatorId, ct)).OrderBy(role => role.Position).ToList();

    public ReportService? ReportsOf(string coordinatorId) => orchestrator.GetCoordinator(coordinatorId)?.Reports;

    public IRoleService? RolesOf(string coordinatorId) => orchestrator.GetCoordinator(coordinatorId)?.Roles;

    public Task<UserSecurityOverview?> GetUserSecurityAsync(string coordinatorId, int userId,
        CancellationToken ct = default) =>
        orchestrator.GetCoordinator(coordinatorId) is { } running
            ? running.UserSecurity.GetAsync(userId, ct)
            : UserSecurityService.ReadAsync(users, securityData, passkeys, passkeyService.IsAvailable, coordinatorId,
                userId, ct);

    public IUserSecurityService? UserSecurityOf(string coordinatorId) =>
        orchestrator.GetCoordinator(coordinatorId)?.UserSecurity;
}
