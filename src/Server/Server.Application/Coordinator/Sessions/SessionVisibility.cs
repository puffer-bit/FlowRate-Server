using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Roles;
using Server.Application.Coordinator.Sessions.Chat;
using Server.Application.Coordinator.Users;
using Server.Application.Mappers;
using Server.Core.Models;
using Server.Core.Models.HybridSession;
using Server.Core.Models.TextChat;
using Shared.Enums;
using Shared.Models;
using Shared.Models.Notifications.SessionInfo;

namespace Server.Application.Coordinator.Sessions;

/// <summary>
/// Which users see which sessions. A user who may not see a session gets nothing of it: not the session, not
/// what happens in it. Keeps the session list of every connected user in step when what it may see changes,
/// telling it about a session as created or deleted.
/// </summary>
public sealed class SessionVisibility : IChatReadAudience, IDisposable
{
    private readonly IMessageSender _messageSender;
    private readonly Lock _lock = new();
    // The sessions each user was last told about, from its first full list on
    private readonly Dictionary<int, HashSet<int>> _shown = new();
    // What decides who sees each session, as it was when it last changed: a new message changes nothing of it
    private readonly Dictionary<int, string> _audiences = new();

    private ICoordinatorPermissions? _permissions;
    private ISessionManager? _sessions;
    private IUserManager? _users;

    public SessionVisibility(IMessageSender messageSender)
    {
        _messageSender = messageSender;
    }

    /// <summary>Starts deciding by the roles; until then nothing is shown to anyone.</summary>
    public void Watch(ICoordinatorPermissions permissions, ISessionManager sessions, IUserManager users)
    {
        _permissions = permissions;
        _sessions = sessions;
        _users = users;
        permissions.PermissionsChanged += Refresh;
    }

    public bool CanView(int userId, SessionModel session) =>
        _permissions?.HasIn(userId, session, Permission.ViewSessions) ?? false;

    public bool CanView(int userId, int sessionId) =>
        _sessions != null && _sessions.TryGetSessionModel(sessionId, out var session) && CanView(userId, session);

    /// <summary>The connected users who may see the session.</summary>
    public IReadOnlyList<int> ConnectedViewers(int sessionId) =>
        _sessions != null && _sessions.TryGetSessionModel(sessionId, out var session)
            ? ConnectedUsers().Where(userId => CanView(userId, session)).ToList()
            : [];

    /// <summary>The sessions the user may see, in their order. They become what the user was told about.</summary>
    public IReadOnlyList<SessionModel> ShowAll(int userId)
    {
        var visible = (_sessions?.GetAllSessionModels() ?? [])
            .Where(session => CanView(userId, session))
            .ToList();
        lock (_lock)
            _shown[userId] = visible.Select(session => session.Id).ToHashSet();
        return visible;
    }

    /// <summary>The session, when the user may see it. It becomes one the user was told about.</summary>
    public SessionModel? Show(int userId, int sessionId)
    {
        if (_sessions == null || !_sessions.TryGetSessionModel(sessionId, out var session)
                              || !CanView(userId, session))
            return null;

        lock (_lock)
            if (_shown.TryGetValue(userId, out var shown))
                shown.Add(sessionId);
        return session;
    }

    /// <summary>Sends something that happened in a session to the connected users who may see it.</summary>
    /// <param name="alsoTo">A user it concerns, who is told even when they may no longer see the session.</param>
    public void Send(int sessionId, BaseMessage message, int? alsoTo = null)
    {
        if (_sessions != null && _sessions.TryGetSessionModel(sessionId, out var session))
            _messageSender.BroadcastMessage(ConnectedUsers()
                .Where(userId => userId == alsoTo || CanView(userId, session)).ToList(), message);
    }

    public void Created(SessionModel session)
    {
        var viewers = ConnectedUsers().Where(userId => CanView(userId, session)).ToList();
        lock (_lock)
            foreach (var userId in viewers)
                if (_shown.TryGetValue(userId, out var shown))
                    shown.Add(session.Id);
        _messageSender.BroadcastMessage(viewers, CreatedNotification(session));
    }

    /// <summary>
    /// Sends the changed session to those who may see it; those who no longer may get it deleted, those who now
    /// may get it created.
    /// </summary>
    public event Action? AudienceChanged;

    public void Reconfigured(SessionModel session)
    {
        if (TakeAudience(session))
            AudienceChanged?.Invoke();
        foreach (var userId in ConnectedUsers())
            Update(userId, session, ReconfiguredNotification(session));
    }

    /// <summary>Tells everyone; a client that never had the session ignores it.</summary>
    public void Deleted(int sessionId, BaseMessage notification)
    {
        AudienceChanged?.Invoke();
        List<int> recipients;
        lock (_lock)
        {
            _audiences.Remove(sessionId);
            recipients = _shown.Where(pair => pair.Value.Contains(sessionId)).Select(pair => pair.Key).ToList();
            foreach (var shown in _shown.Values) shown.Remove(sessionId);
        }
        _messageSender.BroadcastMessage(recipients, notification);
    }

    /// <summary>Brings the session lists of the users in step with what they may see now.</summary>
    public void Refresh(IReadOnlyCollection<int> userIds)
    {
        var sessions = _sessions?.GetAllSessionModels() ?? [];
        foreach (var userId in userIds)
            foreach (var session in sessions)
                Update(userId, session, null);
    }

    private void Update(int userId, SessionModel session, BaseMessage? unchanged)
    {
        var canView = CanView(userId, session);
        bool? wasShown;
        lock (_lock)
        {
            if (_shown.TryGetValue(userId, out var shown))
            {
                wasShown = shown.Contains(session.Id);
                if (canView)
                    shown.Add(session.Id);
                else
                    shown.Remove(session.Id);
            }
            else
                // Its list is still to come, and will be right
                wasShown = null;
        }

        var message = (wasShown, canView) switch
        {
            (true, false) => DeletedNotification(session),
            (false, true) => CreatedNotification(session),
            (_, true) => unchanged,
            _ => null
        };
        if (message != null)
            _messageSender.SendMessageByUserId(userId, message);
    }

    /// <returns>Whether who may see the session changed since it was last taken; true the first time.</returns>
    private bool TakeAudience(SessionModel session)
    {
        var audience = AudienceOf(session);
        lock (_lock)
        {
            if (_audiences.TryGetValue(session.Id, out var previous) && previous == audience)
                return false;
            _audiences[session.Id] = audience;
            return true;
        }
    }

    /// <summary>Everything the permissions in a session are decided by, see CoordinatorRoles.</summary>
    private static string AudienceOf(SessionModel session)
    {
        var overrides = string.Join(';', session.PermissionOverrides
            .OrderBy(o => o.RoleId)
            .Select(o => $"{o.RoleId}:{(ulong)o.Allow}:{(ulong)o.Deny}"));
        return session switch
        {
            ChatSessionModel chat =>
                $"chat|{chat.Kind}|{chat.OwnerUserId}|{string.Join(',', chat.MemberIds.Order())}|{overrides}",
            HybridSessionModel hybrid =>
                $"hybrid|{hybrid.CallModeratorId}|{(hybrid.CallDevices is { } devices ? string.Join(',', devices.Keys.Order()) : "-")}|{overrides}",
            _ => $"{session.SessionType}|{overrides}"
        };
    }

    private IEnumerable<int> ConnectedUsers() =>
        _users?.GetAllConnectedUsers().Keys.ToList() ?? [];

    private static BaseMessage CreatedNotification(SessionModel session) => session switch
    {
        ChatSessionModel chat => new ChatSessionCreatedNotification(chat.ToDto()),
        HybridSessionModel hybrid => new HybridSessionCreatedNotification(hybrid.ToDto()),
        _ => throw new ArgumentOutOfRangeException(nameof(session), session.SessionType, null)
    };

    private static BaseMessage ReconfiguredNotification(SessionModel session) => session switch
    {
        ChatSessionModel chat => new ChatSessionReconfiguredNotification(chat.ToDto()),
        HybridSessionModel hybrid => new HybridSessionReconfiguredNotification(hybrid.ToDto()),
        _ => throw new ArgumentOutOfRangeException(nameof(session), session.SessionType, null)
    };

    private static BaseMessage DeletedNotification(SessionModel session) => session switch
    {
        ChatSessionModel => new ChatSessionDeletedNotification(session.Id),
        HybridSessionModel => new HybridSessionDeletedNotification(session.Id),
        _ => throw new ArgumentOutOfRangeException(nameof(session), session.SessionType, null)
    };

    public void Dispose()
    {
        if (_permissions != null)
            _permissions.PermissionsChanged -= Refresh;
    }
}
