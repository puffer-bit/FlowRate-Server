import assert from 'node:assert/strict';
import test from 'node:test';
import { MediaSourceType } from '../../core/enums/media-source-type.js';
import { MediaType } from '../../core/enums/media-type.js';
import { AV1_DEPENDENCY_DESCRIPTOR, getMediaProfile, getRtxPayloadType, ROUTER_CODECS } from './media-profiles.js';
import { getOfferedRtpParameters, getTransportCcExtensionId, UnsupportedMediaError, type OfferedCodec } from './offered-producer.js';

test('AV1 producers match the router and retain RTX and transport feedback', () => {
    for (const source of [MediaSourceType.Screen, MediaSourceType.Camera]) {
        const profile = getMediaProfile(source, MediaType.Video, { mimeType: 'video/av1' });
        const routerCodec = ROUTER_CODECS.find(codec => codec.mimeType === profile.codec.mimeType);
        assert.ok(routerCodec);
        assert.equal(profile.codec.mimeType, 'video/AV1');
        assert.equal(profile.codec.payloadType, routerCodec.preferredPayloadType);
        assert.equal(profile.codec.clockRate, routerCodec.clockRate);
        assert.equal(profile.rtx, true);
        assert.ok(profile.codec.rtcpFeedback?.some(feedback => feedback.type === 'transport-cc'));
        assert.equal(getRtxPayloadType({ codecs: [{
            kind: 'video', mimeType: 'video/rtx', clockRate: 90000,
            preferredPayloadType: 105, parameters: { apt: profile.codec.payloadType }
        }] }, profile.codec), 105);
    }
});

test('AV1 without retransmissions keeps keyframe feedback', () => {
    const profile = getMediaProfile(MediaSourceType.Screen, MediaType.Video, { mimeType: 'video/AV1', rtx: false });
    assert.equal(profile.rtx, false);
    assert.ok(!profile.codec.rtcpFeedback?.some(feedback => feedback.type === 'nack' && !feedback.parameter));
    assert.ok(profile.codec.rtcpFeedback?.some(feedback => feedback.parameter === 'pli'));
});

test('existing defaults and unsupported codec rejection are preserved', () => {
    assert.equal(getMediaProfile(MediaSourceType.Screen, MediaType.Video).codec.mimeType, 'video/H264');
    assert.equal(getMediaProfile(MediaSourceType.Camera, MediaType.Video).codec.mimeType, 'video/VP8');
    assert.throws(() => getMediaProfile(MediaSourceType.Screen, MediaType.Video, { mimeType: 'video/unknown' }));
    const payloads = ROUTER_CODECS.map(codec => codec.preferredPayloadType);
    assert.equal(new Set(payloads).size, payloads.length);
});
const TRANSPORT_CC = 'http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01';

// The video codecs of a libwebrtc offer, as Chrome and the desktop client make it
const LIBWEBRTC_VIDEO: OfferedCodec[] = [
    { mimeType: 'video/VP8', payloadType: 96, clockRate: 90000, rtxPayloadType: 97 },
    { mimeType: 'video/H264', payloadType: 103, clockRate: 90000, rtxPayloadType: 104,
        parameters: 'level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42001f' },
    { mimeType: 'video/H264', payloadType: 107, clockRate: 90000, rtxPayloadType: 108,
        parameters: 'level-asymmetry-allowed=1;packetization-mode=0;profile-level-id=42e01f' },
    { mimeType: 'video/H264', payloadType: 109, clockRate: 90000, rtxPayloadType: 114,
        parameters: 'level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f' },
    { mimeType: 'video/AV1', payloadType: 45, clockRate: 90000, rtxPayloadType: 46 }
];

test('a producer takes the SSRCs, payload types and extension ids the client offered', () => {
    const profile = getMediaProfile(MediaSourceType.Screen, MediaType.Video);
    const parameters = getOfferedRtpParameters(profile, {
        mid: '3', ssrc: 1111, rtxSsrc: 2222, codecs: LIBWEBRTC_VIDEO,
        headerExtensions: [{ uri: 'urn:ietf:params:rtp-hdrext:toffset', id: 2 }, { uri: TRANSPORT_CC, id: 3 }]
    });

    // Constrained Baseline with packetization mode 1, not Baseline nor mode 0
    assert.equal(parameters.codecs[0]!.payloadType, 109);
    assert.equal(parameters.codecs[0]!.mimeType, 'video/H264');
    assert.deepEqual(parameters.codecs[1], { mimeType: 'video/rtx', payloadType: 114, clockRate: 90000, parameters: { apt: 109 } });
    assert.deepEqual(parameters.encodings, [{ ssrc: 1111, rtx: { ssrc: 2222 } }]);
    assert.deepEqual(parameters.headerExtensions, [{ uri: TRANSPORT_CC, id: 3 }]);
    assert.equal(getTransportCcExtensionId(parameters), 3);
});

test('without an offered RTX stream a producer has neither RTX nor NACK', () => {
    const profile = getMediaProfile(MediaSourceType.Camera, MediaType.Video);
    const parameters = getOfferedRtpParameters(profile, { mid: '1', ssrc: 1111, codecs: LIBWEBRTC_VIDEO });
    assert.equal(parameters.codecs.length, 1);
    assert.equal(parameters.codecs[0]!.payloadType, 96);
    assert.deepEqual(parameters.encodings, [{ ssrc: 1111 }]);
    assert.ok(!parameters.codecs[0]!.rtcpFeedback?.some(feedback => feedback.type === 'nack' && !feedback.parameter));
});

test('AV1 keeps the dependency descriptor under the offered id', () => {
    const profile = getMediaProfile(MediaSourceType.Screen, MediaType.Video, { mimeType: 'video/AV1' });
    const parameters = getOfferedRtpParameters(profile, {
        mid: '1', ssrc: 1111, rtxSsrc: 2222, codecs: LIBWEBRTC_VIDEO,
        headerExtensions: [{ uri: AV1_DEPENDENCY_DESCRIPTOR.uri, id: 11 }]
    });
    assert.equal(parameters.codecs[0]!.payloadType, 45);
    assert.deepEqual(parameters.headerExtensions, [{ uri: AV1_DEPENDENCY_DESCRIPTOR.uri, id: 11 }]);
});

test('an offer without the codec of the session, without SSRC or with layers is refused', () => {
    const voice = getMediaProfile(MediaSourceType.Microphone, MediaType.Audio);
    const opus = { mimeType: 'audio/opus', payloadType: 111, clockRate: 48000, channels: 2 };
    assert.equal(getOfferedRtpParameters(voice, { mid: '0', ssrc: 5, codecs: [opus] }).codecs[0]!.payloadType, 111);
    assert.throws(() => getOfferedRtpParameters(voice, { mid: '0', ssrc: 5, codecs: LIBWEBRTC_VIDEO }), UnsupportedMediaError);
    assert.throws(() => getOfferedRtpParameters(voice, { mid: '0', ssrc: 0, codecs: [opus] }), UnsupportedMediaError);
    assert.throws(() => getOfferedRtpParameters(voice, { mid: '0', ssrc: 5, codecs: [opus], rids: ['h', 'l'] }), UnsupportedMediaError);
    assert.throws(() => getOfferedRtpParameters(getMediaProfile(MediaSourceType.Screen, MediaType.Video), {
        mid: '1', ssrc: 5, codecs: LIBWEBRTC_VIDEO.filter(codec => codec.payloadType !== 109)
    }), UnsupportedMediaError);
});

const HIGH_AT_31: OfferedCodec = { mimeType: 'video/H264', payloadType: 115, clockRate: 90000,
    parameters: 'level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=640c1f' };

test('H.264 High is taken where the client asks for it, at the level of the router', () => {
    const profile = getMediaProfile(MediaSourceType.Screen, MediaType.Video);
    const parameters = getOfferedRtpParameters(profile, { mid: '3', ssrc: 1111, codecs: [...LIBWEBRTC_VIDEO, HIGH_AT_31], h264High: true });
    assert.equal(parameters.codecs[0]!.payloadType, 115);
    assert.equal(parameters.codecs[0]!.parameters?.['profile-level-id'], '640034');
});

test('an offered High is not taken unless asked for: libwebrtc offers it whatever it encodes', () => {
    const profile = getMediaProfile(MediaSourceType.Screen, MediaType.Video);
    const parameters = getOfferedRtpParameters(profile, { mid: '3', ssrc: 1111, codecs: [HIGH_AT_31, ...LIBWEBRTC_VIDEO] });
    assert.equal(parameters.codecs[0]!.payloadType, 109);
    assert.equal(parameters.codecs[0]!.parameters?.['profile-level-id'], '42e01f');
});

test('asked for High without one offered, Constrained Baseline is taken', () => {
    const profile = getMediaProfile(MediaSourceType.Screen, MediaType.Video);
    const parameters = getOfferedRtpParameters(profile, { mid: '3', ssrc: 1111, codecs: LIBWEBRTC_VIDEO, h264High: true });
    assert.equal(parameters.codecs[0]!.payloadType, 109);
});

test('High in packetization mode 0 is not taken', () => {
    const profile = getMediaProfile(MediaSourceType.Screen, MediaType.Video);
    const parameters = getOfferedRtpParameters(profile, {
        mid: '3', ssrc: 1111, h264High: true, codecs: [
            { ...HIGH_AT_31, parameters: 'level-asymmetry-allowed=1;packetization-mode=0;profile-level-id=640c1f' },
            ...LIBWEBRTC_VIDEO
        ]
    });
    assert.equal(parameters.codecs[0]!.payloadType, 109);
});
