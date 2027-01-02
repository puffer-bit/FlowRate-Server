using Server.Application.Coordinator.Authentication;
using Server.Application.Coordinator.Connections;
using Server.Application.Coordinator.Messaging;
using Shared.Enums;
using Shared.Models.Notifications.CoordinatorInfo;
using Shared.Models.Requests.Auth;

namespace Server.Application.Coordinator.Handlers.Authentication;

/// <summary>
/// A new device asks to be added by a device of an account: it gets a code to show and waits, logged out, until the
/// code is approved, declined or expires. One that comes with an invite of a device of the account needs no code: that
/// device is asked at once.
/// </summary>
public class DeviceLinkStartHandler(LoginReplies replies, IAuthenticator authenticator, UserLogin userLogin,
    DeviceLinks links, IConnectionManager connections) : IMessageHandler<DeviceLinkStartRequest>
{
    public async Task<HandleMessageResult> HandleMessage(DeviceLinkStartRequest? request, string connectionId)
    {
        if (request == null)
            return HandleMessageResult.ForbiddenRequest;
        if (replies.LoggedOutConnection(request, connectionId) is not { } connection)
            return HandleMessageResult.ForbiddenRequest;

        if (!authenticator.CheckLoginData(request.ServerPassword))
            return replies.Reject(request, connection);
        if (NewDevice.From(request.NewDevice) is not { } device
            || await userLogin.Devices.IsPublicKeyTakenAsync(device.PublicKey))
            return replies.Reject(request, connection, ErrorCode.InvalidValue);

        IClientConnection? inviter = null;
        if (request.InviteCode != null && !TryFindInviter(request.InviteCode, out inviter))
            return replies.Reject(request, connection, ErrorCode.DeviceLinkNotFound);

        var link = links.Start(connectionId, device, request.Device, connection.IpEndpoint, inviter?.UserId);
        connection.WaitsForDeviceLinkUntil = link.ExpiresAt;
        replies.Send(connectionId, request.ToResponse(DeviceLinks.Format(link.Code), link.ExpiresAt));
        inviter?.Send(new DeviceLinkRequestedNotification(DeviceLinks.Format(link.Code), link.Info, link.Address));
        return HandleMessageResult.NoError;
    }

    // The one who invited has to be there still, logged in to the same account, to answer
    private bool TryFindInviter(string code, out IClientConnection? inviter)
    {
        inviter = null;
        return links.TakeInvite(code) is { } invite
               && connections.TryGetConnectionById(invite.ConnectionId, out inviter)
               && !inviter.IsClosed && inviter.UserId == invite.UserId;
    }
}
