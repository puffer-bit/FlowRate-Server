using Shared.Enums;
using Shared.Models.Media;
using Server.Core.Models.HybridSession;

namespace Server.Application.Coordinator.Events;

/// <summary>Something changed inside one hybrid session.</summary>
public abstract record HybridSessionUpdatedEvent(int SessionId);

public record HybridSessionStateChangedEvent(int SessionId, HybridSessionNodeState State)
    : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionSFUNodeChangedEvent(int SessionId) : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionSFUNodeDisconnectedEvent(int SessionId) : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionSFUNodeConnectedEvent(int SessionId) : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerJoinedEvent(int SessionId, PeerSnapshot Peer) : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerStateChangedEvent(int SessionId, int UserId, HybridSessionPeerState State)
    : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerLeftEvent(int SessionId, int UserId) : HybridSessionUpdatedEvent(SessionId);

/// <summary>The user joined again from another connection, which took the peer and its media over.</summary>
public record HybridSessionPeerReplacedEvent(int SessionId, int UserId, string ReplacedConnectionId)
    : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerKickedEvent(int SessionId, int UserId, int? InitiatorUserId = null, string? Reason = null)
    : HybridSessionUpdatedEvent(SessionId);

/// <summary>The peer was moved out to <paramref name="TargetSessionId"/>; its client is to join there.</summary>
public record HybridSessionPeerMovedOutEvent(int SessionId, int UserId, int TargetSessionId, int InitiatorUserId)
    : HybridSessionUpdatedEvent(SessionId);

/// <summary>The peer was moved in from <paramref name="SourceSessionId"/> and waits for its client to join.</summary>
public record HybridSessionPeerMovedInEvent(int SessionId, PeerSnapshot Peer, int SourceSessionId, int InitiatorUserId)
    : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerApprovedEvent(int SessionId, int UserId, int InitiatorUserId)
    : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerRejectedEvent(int SessionId, int UserId, int? InitiatorUserId = null, string? Reason = null)
    : HybridSessionUpdatedEvent(SessionId);

/// <summary>A listener receives a camera on their active session connection.</summary>
public record HybridSessionPeerStartedVideoShareEvent(int SessionId, int UserId, int ListenerUserId,
    Inbound Inbound, string? ListenerConnectionId = null) : HybridSessionUpdatedEvent(SessionId);

/// <summary>The camera of a peer is on: told to everyone who sees the session, before the tracks go to its peers.</summary>
public record HybridSessionPeerAnnouncedVideoShareEvent(int SessionId, int UserId,
    VideoStream? Stream = null) : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerStoppedVideoShareEvent(int SessionId, int UserId, int? InitiatorUserId = null)
    : HybridSessionUpdatedEvent(SessionId);

/// <summary>A listener started to receive the voice of a peer, on the connection they take part from.</summary>
public record HybridSessionPeerStartedVoiceShareEvent(int SessionId, int UserId, int ListenerUserId, Inbound Inbound,
    string? ListenerConnectionId = null) : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerStoppedVoiceShareEvent(int SessionId, int UserId, int? InitiatorUserId = null)
    : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerStartedScreenShareEvent(int SessionId, int UserId, int? ListenerUserId = null,
    Inbound? Inbound = null, bool HasAudio = false, VideoStream? Stream = null)
    : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerStoppedScreenShareEvent(int SessionId, int UserId, int? InitiatorUserId = null,
    bool IsRestarting = false)
    : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerMuteMicrophoneEvent(int SessionId, int UserId, int? InitiatorUserId = null)
    : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerUnmuteMicrophoneEvent(int SessionId, int UserId, int? InitiatorUserId = null)
    : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerMuteSoundEvent(int SessionId, int UserId, int? InitiatorUserId = null)
    : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerUnmuteSoundEvent(int SessionId, int UserId, int? InitiatorUserId = null)
    : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerStartedWatchingScreenShareEvent(int SessionId, int UserId, int SharerUserId)
    : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerStoppedWatchingScreenShareEvent(int SessionId, int UserId, int SharerUserId)
    : HybridSessionUpdatedEvent(SessionId);

/// <summary>The viewers of the screen of the peer may draw on it, or no more.</summary>
public record HybridSessionScreenDrawingChangedEvent(int SessionId, int SharerUserId, bool IsAllowed)
    : HybridSessionUpdatedEvent(SessionId);

/// <summary>The one who shares forbade the peer to draw on the screen, or allowed it again.</summary>
public record HybridSessionScreenDrawingForbiddenEvent(int SessionId, int UserId, int SharerUserId, bool IsForbidden,
    string? ConnectionId = null) : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerAfkEvent(int SessionId, int UserId, string? Reason)
    : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerNotAfkEvent(int SessionId, int UserId)
    : HybridSessionUpdatedEvent(SessionId);

/// <summary>The SFU started or stopped sending the peer media of the session.</summary>
public record HybridSessionPeerListeningChangedEvent(int SessionId, int UserId, bool IsListening)
    : HybridSessionUpdatedEvent(SessionId);

public record HybridSessionPeerPokedEvent(int SessionId, int UserId, int InitiatorUserId, string? Message,
    string? ConnectionId = null) : HybridSessionUpdatedEvent(SessionId);
