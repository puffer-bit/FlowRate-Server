using Server.Application.Coordinator.Handlers.Users;
using Shared.Enums;
using Shared.Models.DataTransferObjects;
using Shared.Models.Requests.Coordinator;
using Server.Application.Coordinator.Authentication;
using Server.Application.Coordinator.Roles;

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

    public async Task<ErrorCode?> DeleteUserAsync(int userId)
    {
        var removal = _userRemoval
                      ?? throw new InvalidOperationException("This coordinator was built without user removal.");
        // Taken before the deletion, which detaches the user from them
        var connections = _connectionManager.GetUserConnections(userId);
        if (await removal.RemoveAsync(userId) is { } error)
            return error;

        DeleteUserHandler.CloseDeleted(connections, userId);
        return null;
    }

    public Task<IssuedLoginCode> IssueLoginCodeAsync(int userId) =>
        (_loginCodes ?? throw new InvalidOperationException("This coordinator was built without login codes."))
        .IssueAsync(userId);

    public IRoleService Roles =>
        _roles?.Service ?? throw new InvalidOperationException("This coordinator was built without roles.");

    public IUserSecurityService UserSecurity =>
        _userSecurity ?? throw new InvalidOperationException("This coordinator was built without user security.");

    public Moderation.ReportService Reports =>
        _reports ?? throw new InvalidOperationException("This coordinator was built without reports.");

    private Moderation.ModerationService RequireModeration() =>
        _moderation ?? throw new InvalidOperationException("This coordinator was built without moderation.");

    private Authentication.UserSessions RequireDevices() =>
        _devices ?? throw new InvalidOperationException("This coordinator was built without user devices.");
}
