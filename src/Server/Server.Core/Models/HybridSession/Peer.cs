using System.Collections.Immutable;
using Server.Core.Enums;
using Shared.Enums;
using Shared.Enums.WebRTC;

namespace Server.Core.Models.HybridSession;

/// <summary>
/// A participant of a hybrid session. Owns the participant's lifecycle: admission,
/// transport connection and microphone state. Media routing itself stays with the SFU.
/// </summary>
public sealed class Peer
{
    public int UserId { get; }
    /// <summary>The connection of the device the user takes part from; null when not known.</summary>
    public string? ConnectionId { get; private set; }
    public PeerAdmission Admission { get; private set; }
    public HybridSessionPeerState State { get; private set; }
    public bool IsTransportConnected { get; private set; }
    public bool IsMicrophoneMuted { get; private set; } = true;
    public bool IsSoundMuted { get; private set; }
    public bool IsScreenShareActive { get; private set; }
    public bool IsScreenAudioActive { get; private set; }

    /// <summary>The camera of the user is on; everyone who sees the session is told.</summary>
    public bool IsCameraActive { get; private set; }

    /// <summary>How the screen share is sent, while there is one.</summary>
    public VideoStream? ScreenShareStream { get; private set; }

    /// <summary>How the camera is sent, while it is on.</summary>
    public VideoStream? CameraStream { get; private set; }

    /// <summary>
    /// What the peer receives without asking: a person the voices and cameras of the others, a bot nothing.
    /// </summary>
    public bool ReceivesMediaByDefault { get; private set; } = true;

    /// <summary>The peer receives the voices of the others; see <see cref="ReceivesMediaByDefault"/>.</summary>
    public bool ReceivesVoices { get; private set; } = true;

    /// <summary>
    /// The client asks for each camera it wants, so none is sent to it on its own.
    /// </summary>
    public bool IsCameraOnDemand { get; private set; }

    /// <summary>The video codecs the device of the user decodes; null when its client does not tell.</summary>
    public IReadOnlyList<WebRTCVideoCodecs>? DecodedCodecs { get; private set; }

    /// <summary>How the streams of the others are sent to the peer; null for the usual.</summary>
    public ReceiveSettings? ReceiveSettings { get; private set; }

    /// <summary>
    /// The peer receives the cameras of the others without asking for each; see <see cref="ReceivesMediaByDefault"/>
    /// and <see cref="IsCameraOnDemand"/>.
    /// </summary>
    public bool ReceivesCameras { get; private set; } = true;

    /// <summary>
    /// The SFU sends the peer media of the session: a voice, a camera, or a screen share or its sound it watches.
    /// Kept by the session from its inbounds.
    /// </summary>
    public bool IsListening { get; private set; }

    /// <summary>The user stepped away from the keyboard; the reason they gave goes with it.</summary>
    public bool IsAfk { get; private set; }

    /// <summary>
    /// The peer was moved here by someone else and its client has not joined yet; the place is kept only for a while.
    /// </summary>
    public bool IsAwaitingMove { get; private set; }
    public string? AfkReason { get; private set; }

    /// <summary>The users whose screen share the peer watches; replaced whole, so it can be read without the session lock.</summary>
    public ImmutableHashSet<int> WatchedScreenShares { get; private set; } = ImmutableHashSet<int>.Empty;

    /// <summary>Who may draw on the screen share of the peer; kept over a restart of the share.</summary>
    public ScreenDrawing ScreenDrawing { get; private set; } = ScreenDrawing.Off;

    public bool IsApproved => Admission == PeerAdmission.Approved;
    public bool IsRejected => Admission == PeerAdmission.Rejected;
    public bool IsAdmitted => Admission is PeerAdmission.NotRequired or PeerAdmission.Approved;

    /// <summary>Only admitted peers with a connected transport may consume other peers' media.</summary>
    public bool CanReceiveMedia => State == HybridSessionPeerState.Connected;

    private Peer(int userId, PeerAdmission admission, string? connectionId)
    {
        UserId = userId;
        ConnectionId = connectionId;
        Admission = admission;
        State = admission == PeerAdmission.Pending
            ? HybridSessionPeerState.WaitingForApprove
            : HybridSessionPeerState.Connecting;
    }

    /// <param name="mayApprove">The user may let joiners in, so they need nobody to let them in.</param>
    public static Peer Join(int userId, HybridSessionModel session, string? connectionId = null, bool mayApprove = false) =>
        new(userId, session.IsApprovalRequired && !mayApprove ? PeerAdmission.Pending : PeerAdmission.NotRequired,
            connectionId);

    /// <summary>
    /// A peer moved in from another session by someone else: admitted whatever the session asks of joiners, and
    /// waiting for its client to join from the connection it was on.
    /// </summary>
    public static Peer MoveIn(int userId, HybridSessionModel session, string? connectionId)
    {
        var peer = new Peer(userId, PeerAdmission.NotRequired, connectionId)
        {
            State = HybridSessionPeerState.WaitingForServer,
            IsAwaitingMove = true
        };
        return peer;
    }

    /// <summary>
    /// The same user joins again, e.g. after a reconnect or from another device, which takes the peer over.
    /// A rejected peer stays rejected.
    /// </summary>
    public ErrorCode? Rejoin(string? connectionId = null)
    {
        if (IsRejected)
            return ErrorCode.NotAdmitted;

        ConnectionId = connectionId;
        IsAwaitingMove = false;
        ResetSessionState();
        State = IsAdmitted ? HybridSessionPeerState.Connecting : HybridSessionPeerState.WaitingForApprove;
        return null;
    }

    /// <summary>
    /// The SFU transport is up. A peer still waiting for approval keeps waiting and becomes
    /// <see cref="HybridSessionPeerState.Connected"/> only once approved.
    /// </summary>
    public ErrorCode? MarkTransportConnected()
    {
        if (IsRejected)
            return ErrorCode.NotAdmitted;

        IsTransportConnected = true;
        if (IsAdmitted)
            State = HybridSessionPeerState.Connected;
        return null;
    }

    public ErrorCode? Approve()
    {
        if (IsRejected)
            return ErrorCode.AlreadyRejected;
        if (Admission != PeerAdmission.Pending)
            return null;

        Admission = PeerAdmission.Approved;
        State = IsTransportConnected ? HybridSessionPeerState.Connected : HybridSessionPeerState.Connecting;
        return null;
    }

    public ErrorCode? Reject()
    {
        if (IsApproved)
            return ErrorCode.AlreadyApproved;

        Admission = PeerAdmission.Rejected;
        Close();
        return null;
    }

    /// <summary>The SFU node was lost or replaced; the peer has to rejoin.</summary>
    public void WaitForServer()
    {
        if (State == HybridSessionPeerState.Closed)
            return;

        ResetSessionState();
        State = HybridSessionPeerState.WaitingForServer;
    }

    public void Close()
    {
        ResetSessionState();
        State = HybridSessionPeerState.Closed;
    }

    private void ResetSessionState()
    {
        IsTransportConnected = false;
        IsMicrophoneMuted = true;
        IsSoundMuted = false;
        IsScreenShareActive = false;
        IsScreenAudioActive = false;
        IsCameraActive = false;
        ScreenShareStream = null;
        ScreenDrawing = ScreenDrawing.Off;
        CameraStream = null;
        IsAfk = false;
        AfkReason = null;
        WatchedScreenShares = ImmutableHashSet<int>.Empty;
        ResetMediaSubscription();
    }

    private void ResetMediaSubscription() =>
        SetMediaSubscription(voices: ReceivesMediaByDefault, cameras: ReceivesMediaByDefault && !IsCameraOnDemand);

    /// <summary>
    /// Sets what the peer receives without asking (a bot nothing) and starts it over from that, as on joining.
    /// </summary>
    /// <param name="isCameraOnDemand">The client asks for each camera it wants.</param>
    public void UseMediaByDefault(bool receives, bool isCameraOnDemand = false)
    {
        ReceivesMediaByDefault = receives;
        IsCameraOnDemand = isCameraOnDemand;
        ResetMediaSubscription();
    }

    /// <summary>Notes what the device the user joins from decodes; codecs this server does not know are left out.</summary>
    public void SetDecodedCodecs(IEnumerable<WebRTCVideoCodecs>? codecs) =>
        DecodedCodecs = codecs?.Where(codec => codec != WebRTCVideoCodecs.Undefined && Enum.IsDefined(codec))
            .Distinct().ToArray();

    public void SetReceiveSettings(ReceiveSettings? settings) => ReceiveSettings = settings;

    public void SetMediaSubscription(bool voices, bool cameras)
    {
        ReceivesVoices = voices;
        ReceivesCameras = cameras;
    }

    /// <returns>False if the peer already was in the requested state.</returns>
    public bool SetListening(bool isListening)
    {
        if (IsListening == isListening)
            return false;

        IsListening = isListening;
        return true;
    }

    /// <returns>False if the microphone already was in the requested state.</returns>
    public bool SetMicrophoneMuted(bool isMuted)
    {
        if (IsMicrophoneMuted == isMuted)
            return false;

        IsMicrophoneMuted = isMuted;
        return true;
    }

    public bool SetSoundMuted(bool isMuted)
    {
        if (IsSoundMuted == isMuted)
            return false;

        IsSoundMuted = isMuted;
        return true;
    }

    /// <returns>False if the peer already watched the screen share of the user.</returns>
    public bool StartWatchingScreenShare(int userId) => Replace(WatchedScreenShares.Add(userId));

    /// <returns>False if the peer did not watch the screen share of the user.</returns>
    public bool StopWatchingScreenShare(int userId) => Replace(WatchedScreenShares.Remove(userId));

    public void ForgetWatchedScreenShares() => WatchedScreenShares = ImmutableHashSet<int>.Empty;

    private bool Replace(ImmutableHashSet<int> watched)
    {
        if (ReferenceEquals(watched, WatchedScreenShares))
            return false;

        WatchedScreenShares = watched;
        return true;
    }

    /// <returns>False if the peer already was in the requested state with the same reason.</returns>
    public bool SetAfk(bool isAfk, string? reason)
    {
        reason = isAfk && !string.IsNullOrWhiteSpace(reason) ? reason.Trim() : null;
        if (IsAfk == isAfk && AfkReason == reason)
            return false;

        IsAfk = isAfk;
        AfkReason = reason;
        return true;
    }

    /// <param name="hasAudio">The share carries the sound of the shared application or system; ignored when stopped.</param>
    /// <param name="stream">How the picture is sent; null keeps what it is.</param>
    /// <param name="isRestarting">The share stops to start again at once, so the viewers may still draw then.</param>
    public void SetScreenShareActive(bool isActive, bool hasAudio = false, VideoStream? stream = null,
        bool isRestarting = false)
    {
        if (!isActive && !isRestarting)
            ScreenDrawing = ScreenDrawing.Off;
        IsScreenShareActive = isActive;
        IsScreenAudioActive = isActive && hasAudio;
        ScreenShareStream = isActive ? stream ?? ScreenShareStream : null;
    }

    public void SetScreenDrawing(ScreenDrawing drawing) => ScreenDrawing = drawing;

    public void SetCameraActive(bool isActive, VideoStream? stream = null)
    {
        IsCameraActive = isActive;
        CameraStream = isActive ? stream : null;
    }

    public PeerSnapshot ToSnapshot() =>
        new(UserId, State, IsTransportConnected, IsApproved, IsRejected, IsMicrophoneMuted, IsScreenShareActive, IsSoundMuted,
            IsScreenAudioActive, IsAfk, AfkReason, WatchedScreenShares, IsCameraActive, IsListening, ScreenShareStream,
            CameraStream, DecodedCodecs, ScreenDrawing.IsAllowed);
}
