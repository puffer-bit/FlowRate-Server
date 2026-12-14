using Shared.Enums.WebRTC;
using Shared.Models.Media;

namespace Server.Core.Models.HybridSession;

/// <summary>How a screen share or a camera is sent, for those who may watch it.</summary>
/// <param name="Codec">Undefined when not known.</param>
/// <param name="Profile">The H.264 profile; Constrained Baseline for other codecs.</param>
/// <param name="IsRtxEnabled">The sender resends lost packets to the SFU.</param>
public sealed record VideoStream(WebRTCVideoCodecs Codec, H264Profile Profile, bool IsRtxEnabled);

/// <summary>What a sender asks of its stream; the defaults are the usual.</summary>
/// <param name="VideoCodec">Undefined for the usual codec of the source.</param>
public sealed record SendSettings(
    WebRTCVideoCodecs VideoCodec = WebRTCVideoCodecs.Undefined,
    bool IsRtxEnabled = true,
    int KeyFrameRequestDelayMs = 1000,
    bool IsFecEnabled = true,
    bool IsDtxEnabled = false);

/// <summary>What a receiver asks of the streams sent to it; the defaults are the usual.</summary>
public sealed record ReceiveSettings(bool IsVideoNackEnabled = true, bool IsAudioNackEnabled = false);
