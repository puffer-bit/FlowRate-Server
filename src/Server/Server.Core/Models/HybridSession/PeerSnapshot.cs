using Shared.Enums;

namespace Server.Core.Models.HybridSession;

/// <summary>Immutable copy of a <see cref="Peer"/> taken at one moment, safe to pass to events and responses.</summary>
public sealed record PeerSnapshot(
    int UserId,
    HybridSessionPeerState State,
    bool IsTransportConnected,
    bool IsApproved,
    bool IsRejected,
    bool IsMicrophoneMuted,
    bool IsScreenShareActive = false,
    bool IsSoundMuted = false,
    bool IsScreenAudioActive = false,
    bool IsAfk = false,
    string? AfkReason = null,
    IReadOnlyCollection<int>? WatchedScreenShares = null,
    bool IsCameraActive = false,
    bool IsListening = false,
    Shared.Models.Media.H264Profile ScreenShareProfile = Shared.Models.Media.H264Profile.ConstrainedBaseline,
    Shared.Models.Media.H264Profile CameraProfile = Shared.Models.Media.H264Profile.ConstrainedBaseline);
