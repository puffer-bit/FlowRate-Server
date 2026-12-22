using Microsoft.Extensions.Logging;
using Server.Application.Coordinator.Roles;
using Server.Core.Models.User;
using Shared.Enums;

namespace Server.Application.Coordinator.Sessions.Hybrid;

/// <summary>
/// Applies changes of permissions to those already in a hybrid session: who may no longer see it is taken out,
/// who may no longer speak is muted. It is apart from the manager because who sees a session is decided from the
/// sessions of the manager.
/// </summary>
public sealed class HybridSessionAccess : IDisposable
{
    private readonly ILogger _logger;
    private readonly IHybridSessionManager _sessions;
    private readonly ICoordinatorPermissions _permissions;
    private readonly SessionVisibility _visibility;

    public HybridSessionAccess(ILogger logger, IHybridSessionManager sessions, ICoordinatorPermissions permissions,
        SessionVisibility visibility)
    {
        _logger = logger;
        _sessions = sessions;
        _permissions = permissions;
        _visibility = visibility;
        permissions.PermissionsChanged += OnPermissionsChanged;
        visibility.AudienceChanged += OnAudienceChanged;
    }

    private void OnPermissionsChanged(IReadOnlyCollection<int> userIds) => _ = ApplyAsync(userIds);

    private void OnAudienceChanged() => _ = ApplyAsync(null);

    private async Task ApplyAsync(IReadOnlyCollection<int>? userIds)
    {
        foreach (var session in _sessions.GetAllSessions())
        {
            foreach (var peer in session.PeerManager.GetAllPeerSnapshots().Values)
            {
                try
                {
                    if (userIds != null && !userIds.Contains(peer.UserId))
                        continue;
                    if (!_permissions.HasIn(peer.UserId, session.Model, Permission.ViewSessions))
                    {
                        // Stop receiving media as well as sending it after channel access is revoked.
                        var leaveResult = await session.PeerManager.RemovePeerAsync(peer.UserId);
                        if (leaveResult != null)
                            _logger.LogError("Removing user {UserId} from hidden session {SessionId} failed: {Error}",
                                peer.UserId, session.Model.Id, leaveResult);
                        continue;
                    }
                    if (peer.IsMicrophoneMuted || _permissions.HasIn(peer.UserId, session.Model,
                            Permission.ViewSessions | Permission.Speak))
                        continue;

                    // Pause the producer on the SFU even if the client keeps sending audio.
                    var result = await session.PeerManager.SetMicrophoneMutedAsync(UserModel.SystemUserId,
                        peer.UserId, true);
                    if (result is not (null or ErrorCode.MediaNotActive))
                        _logger.LogError("Applying voice permissions for user {UserId} in session {SessionId} failed: {Error}",
                            peer.UserId, session.Model.Id, result);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Applying voice permissions for user {UserId} in session {SessionId} failed.",
                        peer.UserId, session.Model.Id);
                }
            }
        }
    }

    public void Dispose()
    {
        _permissions.PermissionsChanged -= OnPermissionsChanged;
        _visibility.AudienceChanged -= OnAudienceChanged;
    }
}
