using Server.Core.Models.HybridSession;
using Shared.Enums.WebRTC;
using Shared.Models.DataTransferObjects;
using Shared.Models.Media;

namespace Server.Core.Tests.Models;

public class TrackMediaSettingsTests
{
    [Theory]
    [InlineData(MediaSourceType.Camera, MediaType.Video, WebRTCVideoCodecs.VP8)]
    [InlineData(MediaSourceType.Screen, MediaType.Video, WebRTCVideoCodecs.H264)]
    [InlineData(MediaSourceType.Screen, MediaType.Audio, WebRTCVideoCodecs.Undefined)]
    [InlineData(MediaSourceType.Microphone, MediaType.Audio, WebRTCVideoCodecs.Undefined)]
    public void Outbound_OfAnOlderClient_HasTheCodecOfItsSource(MediaSourceType source, MediaType type,
        WebRTCVideoCodecs expected) =>
        Assert.Equal(expected, TrackMediaSettings.ForOutbound(source, type).VideoCodec);

    [Fact]
    public void OlderClients_GetWhatTheSessionTellsThem()
    {
        var told = new HybridMediaSettingsDTO();
        var video = TrackMediaSettings.ForOutbound(MediaSourceType.Screen, MediaType.Video);
        var voice = TrackMediaSettings.ForOutbound(MediaSourceType.Microphone, MediaType.Audio);

        Assert.Equal(told.ScreenCodec, video.VideoCodec);
        Assert.Equal(told.CameraCodec, TrackMediaSettings.ForOutbound(MediaSourceType.Camera, MediaType.Video).VideoCodec);
        Assert.Equal((told.IsVideoNackEnabled, told.IsVideoRtxEnabled, told.KeyFrameRequestDelayMs),
            (video.IsNackEnabled, video.IsRtxEnabled, video.KeyFrameRequestDelayMs));
        Assert.Equal((told.IsOpusFecEnabled, told.IsVoiceDtxEnabled), (voice.IsFecEnabled, voice.IsDtxEnabled));
        Assert.Equal(told.IsVideoNackEnabled, TrackMediaSettings.ForInbound(MediaType.Video).IsNackEnabled);
        Assert.Equal(told.IsAudioNackEnabled, TrackMediaSettings.ForInbound(MediaType.Audio).IsNackEnabled);
    }

    [Fact]
    public void Outbound_OnlyAVoiceHasDtxOnItsOwn()
    {
        Assert.True(TrackMediaSettings.ForOutbound(MediaSourceType.Microphone, MediaType.Audio).IsDtxEnabled);
        Assert.False(TrackMediaSettings.ForOutbound(MediaSourceType.Screen, MediaType.Audio).IsDtxEnabled);
    }

    [Fact]
    public void Outbound_FollowsItsSender()
    {
        var asked = new OutboundStreamSettings
        {
            VideoCodec = WebRTCVideoCodecs.AV1, IsRtxEnabled = false, KeyFrameRequestDelayMs = 300, IsFecEnabled = false,
            IsDtxEnabled = true
        };
        var video = TrackMediaSettings.ForOutbound(MediaSourceType.Screen, MediaType.Video, asked);
        var sound = TrackMediaSettings.ForOutbound(MediaSourceType.Screen, MediaType.Audio, asked);

        Assert.Equal((WebRTCVideoCodecs.AV1, false, false, 300),
            (video.VideoCodec, video.IsNackEnabled, video.IsRtxEnabled, video.KeyFrameRequestDelayMs));
        Assert.Equal((WebRTCVideoCodecs.Undefined, false, true), (sound.VideoCodec, sound.IsFecEnabled, sound.IsDtxEnabled));
    }

    [Fact]
    public void Inbound_FollowsItsReceiverByKind()
    {
        var asked = new InboundStreamSettings { IsVideoNackEnabled = false, IsAudioNackEnabled = true };

        Assert.True(TrackMediaSettings.ForInbound(MediaType.Audio, asked).IsNackEnabled);
        Assert.False(TrackMediaSettings.ForInbound(MediaType.Video, asked).IsNackEnabled);
    }
}
