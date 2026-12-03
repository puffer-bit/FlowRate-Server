import assert from 'node:assert/strict';
import test from 'node:test';
import { createWorker } from 'mediasoup';
import { MediaSourceType } from '../../core/enums/media-source-type.js';
import { MediaType } from '../../core/enums/media-type.js';
import { getClientRtpCapabilities, getMediaProfile, getOfferedRtpParameters, ROUTER_CODECS } from './media-profiles.js';

const TRANSPORT_CC = 'http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01';

test('the router takes a producer under the payload types and extension ids of the client', { timeout: 10000 }, async () => {
    const worker = await createWorker({ logLevel: 'error' });
    try {
        const router = await worker.createRouter({ mediaCodecs: ROUTER_CODECS });
        const sending = await router.createDirectTransport();
        const receiving = await router.createDirectTransport();

        for (const [source, type, codecs] of [
            [MediaSourceType.Screen, MediaType.Video, [
                { mimeType: 'video/H264', payloadType: 109, clockRate: 90000, rtxPayloadType: 114,
                    parameters: 'level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f' }]],
            [MediaSourceType.Camera, MediaType.Video, [{ mimeType: 'video/VP8', payloadType: 96, clockRate: 90000, rtxPayloadType: 97 }]],
            [MediaSourceType.Microphone, MediaType.Audio, [{ mimeType: 'audio/opus', payloadType: 111, clockRate: 48000, channels: 2 }]]
        ] as const) {
            const profile = getMediaProfile(source, type);
            const ssrc = 1000 + source * 10;
            const producer = await sending.produce({
                kind: profile.kind,
                rtpParameters: getOfferedRtpParameters(profile, {
                    mid: String(source), ssrc, rtxSsrc: ssrc + 1, codecs: [...codecs],
                    headerExtensions: [{ uri: TRANSPORT_CC, id: 3 }]
                })
            });
            const consumer = await receiving.consume({
                producerId: producer.id, rtpCapabilities: getClientRtpCapabilities(router.rtpCapabilities)
            });

            // The consumer is in the payload type of the router, whatever the producer was offered with
            assert.equal(consumer.rtpParameters.codecs[0]?.payloadType,
                ROUTER_CODECS.find(codec => codec.mimeType === profile.codec.mimeType)?.preferredPayloadType);
            assert.equal(producer.rtpParameters.encodings?.[0]?.ssrc, ssrc);
        }
    } finally {
        worker.close();
    }
});
