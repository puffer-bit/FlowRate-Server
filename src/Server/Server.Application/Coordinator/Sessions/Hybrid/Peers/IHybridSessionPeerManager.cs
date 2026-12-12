using Shared.Enums;
using Shared.Models.Media;
using Shared.Models.Media.Transport;
using Server.Core.Models.HybridSession;
using Server.Application.Abstractions.Sfu;
using Server.Application.Coordinator.Users;
using Server.Application.Abstractions.Gateway;
using Server.Application.Coordinator.Events;

namespace Server.Application.Coordinator.Sessions.Hybrid.Peers;

public interface IHybridSessionPeerManager : IDisposable
{
    bool IsReady { get; }

    /// <summary>The node the session runs on; null while no node of the pool is available.</summary>
    ISFUGateway? CurrentGateway { get; }

    /// <summary>
    /// Moves the session to another node; peers rejoin there. Null detaches the session from any node: it waits for a node,
    /// peers stay and rejoin by themselves once one is assigned.
    /// </summary>
    Task ChangeGatewayAsync(ISFUGateway? gateway);

    /// <param name="connectionId">
    /// The connection the user joins from. Joining from another connection than the peer has takes the peer over: the
    /// previous connection is out (<see cref="HybridSessionPeerReplacedEvent"/>).
    /// </param>
    /// <param name="pastCapacity">The user may join although the session is full.</param>
    /// <param name="mayApprove">The user may let joiners in, so a session asking for approval admits them at once.</param>
    /// <param name="isBot">The user is a bot, which receives no voices or cameras until it asks.</param>
    /// <param name="isCameraOnDemand">The client asks for each camera it wants.</param>
    /// <param name="decodedCodecs">The video codecs its device decodes; null when it does not tell.</param>
    /// <param name="receiveSettings">How the streams of the others are sent to it; null for the usual.</param>
    Task<(ErrorCode? result, TransportData? transportData)> AddPeerAsync(int userId, string clientEpoch,
        string? connectionId = null, bool pastCapacity = false, bool mayApprove = false, bool isBot = false,
        bool isCameraOnDemand = false, IReadOnlyList<Shared.Enums.WebRTC.WebRTCVideoCodecs>? decodedCodecs = null,
        Shared.Models.Media.InboundStreamSettings? receiveSettings = null);
    Task<ErrorCode?> ConnectPeerAsync(int userId, DTLSParameters dtlsParameters);
    Task<ErrorCode?> ApprovePeerAsync(int initiatorId, int userId);
    Task<ErrorCode?> RejectPeerAsync(int initiatorId, int userId, string? reason = null);
    Task<ErrorCode?> KickPeerAsync(int initiatorId, int userId, string? reason = null);
    Task<ErrorCode?> RemovePeerAsync(int userId);
    /// <summary>Releases membership, notifying the previous device before announcing the departure.</summary>
    Task<ErrorCode?> RemoveReplacedPeerAsync(int userId);
    /// <summary>Removes the peer only while it takes part from this connection.</summary>
    Task<ErrorCode?> RemovePeerOfConnectionAsync(int userId, string connectionId);
    Task KickAllPeersAsync(string? reason = null);

    /// <summary>
    /// Keeps a place for a peer moved in from <paramref name="sourceSessionId"/>: admitted past the capacity and
    /// approval, it waits for its client to join from <paramref name="connectionId"/>. Fails with
    /// <see cref="ErrorCode.Conflict"/> when the user already takes part in this session.
    /// </summary>
    Task<ErrorCode?> MoveInPeerAsync(int initiatorId, int userId, string? connectionId, int sourceSessionId);
    /// <summary>
    /// Takes the peer out to <paramref name="targetSessionId"/>, as long as it still takes part from
    /// <paramref name="connectionId"/>; its media here is released.
    /// </summary>
    Task<ErrorCode?> MoveOutPeerAsync(int initiatorId, int userId, string? connectionId, int targetSessionId);
    /// <summary>Gives up the place kept for a moved peer whose client has not joined; a joined peer stays.</summary>
    Task<ErrorCode?> RemoveUnclaimedPeerAsync(int userId);
    /// <summary>Whether the user takes part, and from which connection.</summary>
    bool TryGetPeerConnection(int userId, out string? connectionId);

    /// <param name="offer">The stream as the client offered it; the producer takes its SSRCs and payload types.</param>
    Task<(ErrorCode? result, Outbound? outbound)> StartVoiceShareAsync(int userId, OutboundOffer offer);
    Task<ErrorCode?> StopVoiceShareAsync(int initiatorId, int userId);
    Task<ErrorCode?> SetMicrophoneMutedAsync(int initiatorId, int userId, bool isMuted);
    Task<ErrorCode?> SetSoundMutedAsync(int initiatorId, int userId, bool isMuted);
    Task<ErrorCode?> SetAfkAsync(int userId, bool isAfk, string? reason);
    Task<ErrorCode?> PokeAsync(int initiatorId, int userId, string? message);

    Task<(ErrorCode? result, Outbound? outbound)> StartVideoShareAsync(int userId, OutboundOffer offer);
    Task<ErrorCode?> StopVideoShareAsync(int initiatorId, int userId);
    /// <param name="audioOffer">The sound of the shared application or system, null for none.</param>
    Task<(ErrorCode? result, Outbound? outbound, Outbound? audioOutbound)> StartScreenShareAsync(int userId,
        OutboundOffer offer, OutboundOffer? audioOffer = null);
    /// <param name="isRestarting">The share starts again at once, which the others are told.</param>
    Task<ErrorCode?> StopScreenShareAsync(int initiatorId, int userId, bool isRestarting = false);
    /// <returns>The inbound of the picture and, when the share carries sound, the inbound of the sound.</returns>
    /// <param name="source">The screen share or the camera of the user.</param>
    Task<(ErrorCode? result, Inbound? inbound, Inbound? audioInbound)> SetVideoWatchAsync(
        int listenerUserId, int userId, MediaSourceType source, bool isWatching);
    Task<ErrorCode?> ResumeInboundsAsync(int listenerUserId, IReadOnlyCollection<string> inboundIds);
    /// <summary>
    /// Whether the peer receives the voices and the cameras of the others: the running ones are sent at once, given
    /// up ones dropped without a notice.
    /// </summary>
    Task<ErrorCode?> SetMediaSubscriptionAsync(int userId, bool voices, bool cameras);

    bool HasPeer(int userId);
    /// <summary>The user was moved here and the place kept for them is not taken yet.</summary>
    bool IsAwaitingMove(int userId);
    /// <summary>
    /// False only when the user is a peer from another connection: the media of the peer is not this connection's.
    /// </summary>
    bool IsPeerOf(int userId, string connectionId);
    IReadOnlyDictionary<int, PeerSnapshot> GetAllPeerSnapshots();
}
