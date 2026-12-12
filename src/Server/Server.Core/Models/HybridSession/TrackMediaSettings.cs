using Shared.Enums.WebRTC;
using Shared.Models.Media;

namespace Server.Core.Models.HybridSession;

/// <summary>How a track we receive from a peer is sent.</summary>
/// <param name="VideoCodec">The codec of a video track; Undefined for audio.</param>
/// <param name="IsNackEnabled">The SFU asks for lost video packets again, which the client resends on RTX.</param>
/// <param name="KeyFrameRequestDelayMs">How long the SFU waits before passing on another keyframe request.</param>
/// <param name="IsDtxEnabled">An Opus voice sends next to nothing while silent.</param>
public sealed record OutboundMediaSettings(
    WebRTCVideoCodecs VideoCodec,
    bool IsNackEnabled,
    bool IsRtxEnabled,
    int KeyFrameRequestDelayMs,
    bool IsFecEnabled,
    bool IsDtxEnabled);

/// <summary>How a track is sent to a peer that receives it.</summary>
/// <param name="IsNackEnabled">The SFU resends lost packets when the receiver asks.</param>
public sealed record InboundMediaSettings(bool IsNackEnabled);

/// <summary>What each track is sent with: as the peer at its end asks, or the usual for those who do not.</summary>
public static class TrackMediaSettings
{
    /// <param name="asked">What the sender asks of its stream; null from older clients.</param>
    public static OutboundMediaSettings ForOutbound(MediaSourceType sourceType, MediaType mediaType,
        SendSettings? asked = null)
    {
        // A film or music in a screen share is not a pause, so only a voice goes quiet on its own
        asked ??= new SendSettings(IsDtxEnabled: sourceType == MediaSourceType.Microphone);

        return new OutboundMediaSettings(
            mediaType != MediaType.Video ? WebRTCVideoCodecs.Undefined
                : asked.VideoCodec != WebRTCVideoCodecs.Undefined ? asked.VideoCodec
                : DefaultCodec(sourceType),
            // The client resends only on RTX, so one goes with the other
            IsNackEnabled: asked.IsRtxEnabled,
            IsRtxEnabled: asked.IsRtxEnabled,
            asked.KeyFrameRequestDelayMs,
            asked.IsFecEnabled,
            asked.IsDtxEnabled);
    }

    /// <param name="asked">What the receiver asks of the streams sent to it; null from older clients.</param>
    public static InboundMediaSettings ForInbound(MediaType mediaType, ReceiveSettings? asked = null)
    {
        asked ??= new ReceiveSettings();
        return new InboundMediaSettings(mediaType == MediaType.Audio ? asked.IsAudioNackEnabled : asked.IsVideoNackEnabled);
    }

    // What older clients read in the session too, see HybridMediaSettingsDTO
    private static WebRTCVideoCodecs DefaultCodec(MediaSourceType sourceType) =>
        sourceType == MediaSourceType.Camera ? WebRTCVideoCodecs.VP8 : WebRTCVideoCodecs.H264;
}
