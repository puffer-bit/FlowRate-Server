import type { RtpCodecParameters, RtpHeaderExtensionParameters, RtpParameters } from 'mediasoup/types';
import { getH264Profile, H264, H264_HIGH, type H264Profile } from './h264.js';
import { getProducerHeaderExtensions, TRANSPORT_CC_URI, type MediaProfile } from './media-profiles.js';

/** A codec of a stream a client offers to send, by the payload type of its own offer. */
export interface OfferedCodec {
    mimeType: string;
    payloadType: number;
    clockRate: number;
    channels?: number;
    /** The fmtp line, as the offer has it. */
    parameters?: string;
    /** 0 or absent when the client resends nothing of it. */
    rtxPayloadType?: number;
}

export interface OfferedHeaderExtension {
    uri: string;
    id: number;
}

/** A stream a client offers to send: the SSRCs, payload types and extension ids are its own. */
export interface OutboundOffer {
    mid: string;
    ssrc: number;
    rtxSsrc?: number;
    codecs: OfferedCodec[];
    headerExtensions?: OfferedHeaderExtension[];
    rids?: string[];
    /**
     * The client encodes H.264 High. Its WebRTC engine offers every common profile whatever it encodes,
     * so High is taken only when this asks for it.
     */
    h264High?: boolean;
}

/** No codec of an offer fits the profile of its source: the client cannot send what the session uses. */
export class UnsupportedMediaError extends Error {}

function parseFormatParameters(line: string | undefined): Record<string, string> {
    const result: Record<string, string> = {};
    for (const part of (line ?? '').split(';')) {
        const at = part.indexOf('=');
        if (at > 0)
            result[part.slice(0, at).trim().toLowerCase()] = part.slice(at + 1).trim();
    }
    return result;
}

/** The H.264 profile of an offered codec, undefined when the SFU does not take it. */
function offeredH264Profile(offered: OfferedCodec): H264Profile | undefined {
    const parameters = parseFormatParameters(offered.parameters);
    return parameters['packetization-mode'] === String(H264.parameters['packetization-mode'])
        ? getH264Profile(parameters['profile-level-id'])
        : undefined;
}

function isSameCodec(offered: OfferedCodec, codec: RtpCodecParameters): boolean {
    return offered.mimeType.toLowerCase() === codec.mimeType.toLowerCase() && offered.clockRate === codec.clockRate &&
        (codec.mimeType.toLowerCase() !== 'audio/opus' || (offered.channels ?? 0) === (codec.channels ?? 2));
}

/** The offered codec to take for the one of the profile, and that one as the producer has it. */
function chooseCodec(codec: RtpCodecParameters, offer: OutboundOffer): { offered: OfferedCodec; codec: RtpCodecParameters } | undefined {
    const candidates = offer.codecs.filter(candidate => isSameCodec(candidate, codec));
    if (codec.mimeType.toLowerCase() !== 'video/h264')
        return candidates[0] && { offered: candidates[0], codec };

    // High only where the client asks for it and offers it, otherwise Constrained Baseline
    const high = offer.h264High ? candidates.find(candidate => offeredH264Profile(candidate) === 'high') : undefined;
    if (high)
        // As plain High (6400): mediasoup reads 640c as Constrained High, another profile
        return { offered: high, codec: { ...codec, parameters: { ...H264_HIGH.parameters } } };

    const baseline = candidates.find(candidate => offeredH264Profile(candidate) === 'baseline');
    return baseline && { offered: baseline, codec };
}

/**
 * The producer parameters of an offered stream: the codec of the profile under the payload type the
 * client offered it with, its RTX where the profile wants one and the client offered it, and the
 * header extensions the SFU reads under the ids of the client.
 * @throws UnsupportedMediaError when no offered codec fits, or the offer is one the SFU cannot take.
 */
export function getOfferedRtpParameters(profile: MediaProfile, offer: OutboundOffer): RtpParameters {
    if (offer.rids && offer.rids.length > 0)
        throw new UnsupportedMediaError('Simulcast layers are not supported');
    if (!offer.ssrc)
        throw new UnsupportedMediaError('The offered stream has no SSRC');

    const chosen = chooseCodec(profile.codec, offer);
    if (!chosen)
        throw new UnsupportedMediaError(`None of the offered codecs is ${profile.codec.mimeType}`);

    const { offered } = chosen;
    const rtxPayloadType = profile.rtx && offer.rtxSsrc && offered.rtxPayloadType ? offered.rtxPayloadType : undefined;
    const codec: RtpCodecParameters = {
        ...chosen.codec,
        payloadType: offered.payloadType,
        // Without RTX the client resends nothing, so a NACK of the SFU would go unanswered
        rtcpFeedback: rtxPayloadType === undefined
            ? (profile.codec.rtcpFeedback ?? []).filter(feedback => !(feedback.type === 'nack' && !feedback.parameter))
            : profile.codec.rtcpFeedback ?? []
    };

    const wanted: string[] = getProducerHeaderExtensions(codec).map(extension => extension.uri);
    const headerExtensions: RtpHeaderExtensionParameters[] = (offer.headerExtensions ?? [])
        .filter(extension => wanted.includes(extension.uri))
        .map(extension => ({ uri: extension.uri as RtpHeaderExtensionParameters['uri'], id: extension.id }));

    return {
        codecs: rtxPayloadType === undefined
            ? [codec]
            : [codec, {
                mimeType: `${profile.kind}/rtx`, payloadType: rtxPayloadType, clockRate: codec.clockRate,
                parameters: { apt: codec.payloadType }
            }],
        encodings: [rtxPayloadType === undefined ? { ssrc: offer.ssrc } : { ssrc: offer.ssrc, rtx: { ssrc: offer.rtxSsrc! } }],
        headerExtensions
    };
}

export function getTransportCcExtensionId(parameters: RtpParameters): number | undefined {
    return parameters.headerExtensions?.find(extension => extension.uri === TRANSPORT_CC_URI)?.id;
}
