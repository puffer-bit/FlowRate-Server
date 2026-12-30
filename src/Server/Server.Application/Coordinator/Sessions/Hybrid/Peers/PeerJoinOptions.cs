using Server.Core.Models.HybridSession;
using Shared.Enums.WebRTC;

namespace Server.Application.Coordinator.Sessions.Hybrid.Peers;

/// <summary>What a user may do on joining a session, and what its client asks for; the defaults are of an older client.</summary>
/// <param name="PastCapacity">The user may join although the session is full.</param>
/// <param name="MayApprove">The user may let joiners in, so a session asking for approval admits them at once.</param>
/// <param name="IsBot">The user is a bot, which receives no voices or cameras until it asks.</param>
/// <param name="IsCameraOnDemand">The client asks for each camera it wants.</param>
/// <param name="DecodedCodecs">The video codecs its device decodes; null when it does not tell.</param>
/// <param name="ReceiveSettings">How the streams of the others are sent to it; null for the usual.</param>
public sealed record PeerJoinOptions(
    bool PastCapacity = false,
    bool MayApprove = false,
    bool IsBot = false,
    bool IsCameraOnDemand = false,
    IReadOnlyList<WebRTCVideoCodecs>? DecodedCodecs = null,
    ReceiveSettings? ReceiveSettings = null,
    bool IsResumable = false,
    Guid? DeviceId = null)
{
    public static PeerJoinOptions Default { get; } = new();
}
