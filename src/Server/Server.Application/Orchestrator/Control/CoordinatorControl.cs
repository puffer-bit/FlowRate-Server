using Server.Application.Abstractions.Persistence;
using Server.Application.Mappers;
using Shared.Models.DataTransferObjects;
using Shared.Models.Requests.Coordinator;

namespace Server.Application.Orchestrator.Control;

public sealed class CoordinatorControl(
    IOrchestratorInstance orchestrator,
    IBanRepository bans,
    IUserSessionRepository devices,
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

    public async Task<bool> RemoveDeviceAsync(string coordinatorId, int userId, Guid deviceId,
        CancellationToken ct = default) =>
        orchestrator.GetCoordinator(coordinatorId) is { } running
            ? await running.EndDeviceAsync(userId, deviceId)
            : await devices.DeleteAsync(coordinatorId, userId, deviceId, ct);
}
