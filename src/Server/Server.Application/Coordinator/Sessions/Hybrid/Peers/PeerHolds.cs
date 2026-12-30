using Shared.Models.Media;
using Server.Core.Models.HybridSession;

namespace Server.Application.Coordinator.Sessions.Hybrid.Peers;

/// <summary>A place kept for a user whose connection was lost.</summary>
/// <param name="Address">The address they were connected from.</param>
public sealed record HeldPeer(int UserId, Guid? DeviceId, string? Address);

/// <summary>The session as a returning client finds it.</summary>
/// <param name="Inbounds">The streams the SFU has for the client.</param>
/// <param name="Outbounds">The streams of the client.</param>
public sealed record ResumedPeer(IReadOnlyDictionary<int, PeerSnapshot> Peers, IReadOnlyList<Inbound> Inbounds,
    IReadOnlyList<Outbound> Outbounds);
