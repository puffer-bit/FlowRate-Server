using Shared.Enums;
using Shared.Models.DataTransferObjects;
using Shared.Models.Requests.Coordinator;

namespace Server.Application.Coordinator;

// What the control panel changes in a running coordinator, so its connected users see the change at once
public partial class CoordinatorInstance
{
    public Task<List<BanDTO>> ListBansAsync() => RequireModeration().ListAsync();

    public async Task<ErrorCode?> BanAsync(int actorId, CoordinatorBanRequest request) =>
        (await RequireModeration().BanAsync(actorId, request)).Error;

    public Task<ErrorCode?> RevokeBanAsync(int actorId, Guid banId) => RequireModeration().RevokeAsync(actorId, banId);

    public async Task<IReadOnlySet<Guid>> GetOnlineDevicesAsync(int userId) =>
        (await RequireDevices().GetAsync(userId, null)).Where(device => device.IsOnline).Select(device => device.Id)
        .ToHashSet();

    public Task<bool> EndDeviceAsync(int userId, Guid deviceId) => RequireDevices().EndAsync(userId, deviceId);

    private Moderation.ModerationService RequireModeration() =>
        _moderation ?? throw new InvalidOperationException("This coordinator was built without moderation.");

    private Authentication.UserSessions RequireDevices() =>
        _devices ?? throw new InvalidOperationException("This coordinator was built without user devices.");
}
