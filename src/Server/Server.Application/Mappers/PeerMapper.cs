using Shared.Models.DataTransferObjects;
using Server.Core.Models.HybridSession;

namespace Server.Application.Mappers;

public static class PeerMapperExtensions
{
    public static PeerDTO ToDto(this PeerSnapshot peer)
    {
        ArgumentNullException.ThrowIfNull(peer);

        return new PeerDTO
        {
            UserId = peer.UserId,
            State = peer.State,
            IsConnected = peer.IsTransportConnected,
            IsApproved = peer.IsApproved,
            IsRejected = peer.IsRejected,
            IsMicrophoneMuted = peer.IsMicrophoneMuted,
            IsSoundMuted = peer.IsSoundMuted,
            IsScreenShareActive = peer.IsScreenShareActive,
            IsScreenAudioActive = peer.IsScreenAudioActive,
            IsVideoShareActive = peer.IsCameraActive,
            ScreenShareProfile = peer.ScreenShareStream?.Profile ?? default,
            VideoShareProfile = peer.CameraStream?.Profile ?? default,
            ScreenShareStream = peer.ScreenShareStream?.ToDto(),
            VideoShareStream = peer.CameraStream?.ToDto(),
            DecodedCodecs = peer.DecodedCodecs?.ToList(),
            IsListening = peer.IsListening,
            IsAfk = peer.IsAfk,
            AfkMessage = peer.AfkReason,
            IsScreenDrawingAllowed = peer.IsScreenDrawingAllowed,
            WatchedScreenShares = peer.WatchedScreenShares?.ToList() ?? []
        };
    }
}
