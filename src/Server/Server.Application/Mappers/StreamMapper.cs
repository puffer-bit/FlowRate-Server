using Server.Core.Models.HybridSession;
using Shared.Enums.WebRTC;
using Shared.Models.Media;

namespace Server.Application.Mappers;

public static class StreamMapperExtensions
{
    public static SendSettings ToModel(this OutboundStreamSettings settings) =>
        new(settings.VideoCodec, settings.IsRtxEnabled, settings.KeyFrameRequestDelayMs, settings.IsFecEnabled,
            settings.IsDtxEnabled);

    public static ReceiveSettings ToModel(this InboundStreamSettings settings) =>
        new(settings.IsVideoNackEnabled, settings.IsAudioNackEnabled);

    /// <param name="outbound">A video the SFU took.</param>
    public static VideoStream ToVideoStream(this Outbound outbound) => new(
        outbound.MimeType.ToLowerInvariant() switch
        {
            "video/vp8" => WebRTCVideoCodecs.VP8,
            "video/h264" => WebRTCVideoCodecs.H264,
            "video/av1" => WebRTCVideoCodecs.AV1,
            _ => WebRTCVideoCodecs.Undefined
        },
        outbound.Profile,
        IsRtxEnabled: outbound.RtxSSRC != 0);

    public static VideoStreamInfo ToDto(this VideoStream stream) => new()
    {
        Codec = stream.Codec,
        Profile = stream.Profile,
        IsRtxEnabled = stream.IsRtxEnabled
    };
}
