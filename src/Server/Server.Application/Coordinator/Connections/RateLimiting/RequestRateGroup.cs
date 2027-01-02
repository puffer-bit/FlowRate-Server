using Shared.Models.Media;
using Server.Core.Models.Coordinator.Settings;
using Shared.Models;
using Shared.Models.Requests.Auth;
using Shared.Models.Requests.Coordinator;
using Shared.Models.Requests.Coordinator.Devices;
using Shared.Models.Requests.Coordinator.Security;
using Shared.Models.Requests.SessionActions.ChatSession;
using Shared.Models.Requests.SessionActions.Generic;
using Shared.Models.Requests.SessionActions.HybridSession;
using Shared.Models.Requests.Heartbeat;

namespace Server.Application.Coordinator.Connections.RateLimiting;

public enum RequestRateGroup
{
    Authentication,
    SessionManagement,
    SessionLayout,
    SessionMedia,
    MicrophoneMute,
    Drawing,
    InboundResume,
    Moderation,
    ChatWrite,
    ChatRead,
    PushRegistration,
    MediaToken,
    Query,
    Heartbeat
}

public readonly record struct RateLimit(int Capacity, double RefillPerSecond)
{
    public static RateLimit PerPeriod(int count, TimeSpan period) => new(count, count / period.TotalSeconds);
}

/// <summary>
/// The rate limits of one coordinator. New settings are applied while it runs; whoever keeps token buckets made
/// from these limits watches <see cref="Version"/> and makes them anew when it changes.
/// </summary>
public sealed class RequestRateLimits
{
    public static readonly RequestRateLimits Default = new(CoordinatorRateLimitSettings.Default);

    // Not a setting: clients send a part every 50 ms, and more would only load the others
    private static readonly RateLimit Drawing = new(25, 25);

    private volatile CoordinatorRateLimitSettings _settings;
    private int _version;

    public RequestRateLimits(CoordinatorRateLimitSettings settings)
    {
        _settings = settings;
    }

    /// <summary>Grows with every <see cref="Apply"/>.</summary>
    public int Version => Volatile.Read(ref _version);

    public RateLimit Global => From(_settings.Global);
    public RateLimit AuthenticationPerIp => From(_settings.AuthenticationPerIp);
    public int MaxRejectionsPerWindow => _settings.MaxRejectionsPerWindow;
    public TimeSpan RejectionWindow => TimeSpan.FromSeconds(_settings.RejectionWindowSeconds);
    public int MaxConnectionsPerIp => _settings.MaxConnectionsPerIp;

    public void Apply(CoordinatorRateLimitSettings settings)
    {
        _settings = settings;
        Interlocked.Increment(ref _version);
    }

    private static RateLimit From(RequestRateSetting setting) =>
        RateLimit.PerPeriod(setting.Count, TimeSpan.FromSeconds(setting.PeriodSeconds));

    public RateLimit For(RequestRateGroup group)
    {
        var settings = _settings;
        return group switch
        {
            RequestRateGroup.Authentication => From(settings.AuthenticationPerIp),
            RequestRateGroup.SessionManagement => From(settings.SessionManagement),
            RequestRateGroup.SessionLayout => From(settings.SessionLayout),
            RequestRateGroup.SessionMedia => From(settings.SessionMedia),
            RequestRateGroup.MicrophoneMute => From(settings.MicrophoneMute),
            RequestRateGroup.Drawing => Drawing,
            RequestRateGroup.InboundResume => From(settings.InboundResume),
            RequestRateGroup.Moderation => From(settings.Moderation),
            RequestRateGroup.ChatWrite => From(settings.ChatWrite),
            RequestRateGroup.ChatRead => From(settings.ChatRead),
            RequestRateGroup.PushRegistration => From(settings.PushRegistration),
            RequestRateGroup.MediaToken => From(settings.MediaToken),
            RequestRateGroup.Query => From(settings.Query),
            RequestRateGroup.Heartbeat => From(settings.Heartbeat),
            _ => throw new ArgumentOutOfRangeException(nameof(group), group, null)
        };
    }

    public static RequestRateGroup GroupOf(BaseMessage message) => message switch
    {
        AuthRequest => RequestRateGroup.Authentication,
        // A proof can be guessed like a login, so it counts against the same limit per IP
        UserSetPasswordRequest or UserTwoFactorSetupRequest or UserTwoFactorEnableRequest
            or UserTwoFactorDisableRequest or UserPasskeyOptionsRequest or UserPasskeyRegisterRequest
            or UserPasskeyDeleteRequest or UserRecoveryKeyResetRequest or UserDeleteAccountRequest => RequestRateGroup.Authentication,
        // A link code can be guessed like a login code
        DeviceLinkInfoRequest or DeviceLinkApproveRequest or DeviceInviteRequest => RequestRateGroup.Authentication,
        CreateSessionRequest or DeleteSessionRequest or ChangeChatSessionSettingsRequest or ChangeHybridSessionSettingsRequest
            or ChangeSessionPermissionsRequest
            => RequestRateGroup.SessionManagement,
        CreateSessionCategoryRequest or RenameSessionCategoryRequest or DeleteSessionCategoryRequest
            or MoveSessionRequest or MoveSessionCategoryRequest => RequestRateGroup.SessionLayout,
        // One for each camera of the session, right after joining it
        HybridSessionSetScreenShareWatchRequest { Source: MediaSourceType.Camera } => RequestRateGroup.InboundResume,
        LeaveSessionRequest
            or HybridSessionJoinRequest or HybridSessionConnectTransportRequest
            or HybridSessionStartVoiceRequest or HybridSessionStopVoiceRequest
            or HybridSessionStartVideoRequest or HybridSessionStopVideoRequest
            or HybridSessionStartScreenShareRequest or HybridSessionStopScreenShareRequest
            or HybridSessionSetScreenShareWatchRequest or HybridSessionSetMediaSubscriptionRequest
            => RequestRateGroup.SessionMedia,
        HybridSessionSetMicrophoneMuteRequest or HybridSessionSetSoundMuteRequest
            or HybridSessionSetAfkRequest or HybridSessionSetScreenDrawingRequest => RequestRateGroup.MicrophoneMute,
        HybridSessionDrawRequest => RequestRateGroup.Drawing,
        HybridSessionResumeInboundsRequest => RequestRateGroup.InboundResume,
        ApproveUserRequest or RejectUserRequest or KickFromSessionRequest or HybridSessionMovePeerRequest
            or CoordinatorCreateRoleRequest or CoordinatorUpdateRoleRequest or CoordinatorDeleteRoleRequest
            or CoordinatorReorderRolesRequest or CoordinatorAssignRoleRequest or CoordinatorUnassignRoleRequest
            or CoordinatorFreezeRequest or CoordinatorBanRequest or CoordinatorDeleteUserRequest or CoordinatorRevokeBanRequest
            or CoordinatorSetReportClosedRequest or CoordinatorDeleteReportedMessageRequest
            or CoordinatorCreateBotRequest or CoordinatorBotLoginCodeRequest or CoordinatorDeleteBotRequest
            => RequestRateGroup.Moderation,
        SetMessagePinnedRequest or SendMessageRequest or ForwardMessageRequest or SetMessageReactionRequest or EditMessageRequest or DeleteMessageRequest or ChatTypingRequest
            or HybridSessionPokeRequest or CoordinatorSetContactRequest or CoordinatorSetBlockedRequest
            or CoordinatorReportMessageRequest or CoordinatorReportUserRequest
            => RequestRateGroup.ChatWrite,
        ChatPinnedMessagesRequest or ChatHistoryWindowRequest or ChatSessionMessageRequest or ChatSessionHistoryPageRequest
            or ChatSessionChangesRequest or ChatReadStatesRequest or ChatMarkReadRequest or ChatViewersRequest
            or ChatMessageReadersRequest or ChatLinkPreviewRequest => RequestRateGroup.ChatRead,
        RegisterPushTokenRequest or UnregisterPushTokenRequest => RequestRateGroup.PushRegistration,
        MediaTokenRequest => RequestRateGroup.MediaToken,
        HeartbeatRequest => RequestRateGroup.Heartbeat,
        _ => RequestRateGroup.Query
    };
}
