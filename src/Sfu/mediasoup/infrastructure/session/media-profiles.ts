import { MediaSourceType } from '../../core/enums/media-source-type.js';
import { MediaType } from '../../core/enums/media-type.js';
import type { MediaKind, RtcpFeedback, RtpCapabilities, RtpCodecCapability, RtpCodecParameters, RtpHeaderExtensionParameters, RtpParameters } from 'mediasoup/types';

const OPUS = { mimeType: 'audio/opus', clockRate: 48000, channels: 2, payloadType: 100 };
const VP8 = { mimeType: 'video/VP8', clockRate: 90000, payloadType: 96 };
const AV1 = { mimeType: 'video/AV1', clockRate: 90000, payloadType: 104 };
const H264 = {
    mimeType: 'video/H264',
    clockRate: 90000,
    payloadType: 102,
    parameters: {
        'packetization-mode': 1,
        'profile-level-id': '42e01f',
        'level-asymmetry-allowed': 1
    }
};
/**
 * H.264 High next to Constrained Baseline, at the highest level (5.2): libwebrtc offers High at 3.1
 * whatever it sends, and the level only tells a decoder what to be ready for.
 */
const H264_HIGH = {
    mimeType: 'video/H264',
    clockRate: 90000,
    payloadType: 106,
    parameters: {
        'packetization-mode': 1,
        'profile-level-id': '640034',
        'level-asymmetry-allowed': 1
    }
};

const VIDEO_CODECS: Record<string, RtpCodecParameters> = {
    'video/vp8': VP8,
    'video/h264': H264,
    'video/av1': AV1
};

const PLI_FIR_FEEDBACK: RtcpFeedback[] = [
    { type: 'nack', parameter: 'pli' },
    { type: 'ccm', parameter: 'fir' }
];

const NACK_FEEDBACK: RtcpFeedback = { type: 'nack', parameter: '' };

const TRANSPORT_CC_FEEDBACK: RtcpFeedback = { type: 'transport-cc', parameter: '' };

/**
 * The header extensions a producer is read with. A client that sends the transport-wide sequence number
 * gets transport-cc feedback on it, and estimates the bandwidth by the delays. The ids are the ones the
 * client offered (see getOfferedRtpParameters); these are only the ones of tests.
 */
export const PRODUCER_HEADER_EXTENSIONS: RtpHeaderExtensionParameters[] = [
    { uri: 'http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01', id: 5 }
];


/** AV1 keyframe detection in mediasoup requires this extension, including for a single layer. */
export const AV1_DEPENDENCY_DESCRIPTOR: RtpHeaderExtensionParameters = {
    uri: 'https://aomediacodec.github.io/av1-rtp-spec/#dependency-descriptor-rtp-header-extension', id: 6
};

export function getProducerHeaderExtensions(codec: RtpCodecParameters): RtpHeaderExtensionParameters[] {
    return codec.mimeType.toLowerCase() === 'video/av1'
        ? [...PRODUCER_HEADER_EXTENSIONS, AV1_DEPENDENCY_DESCRIPTOR]
        : PRODUCER_HEADER_EXTENSIONS;
}

/** Codecs of every session router; each profile below must match one of them. */
export const ROUTER_CODECS: RtpCodecCapability[] = [
    { kind: 'audio', mimeType: OPUS.mimeType, clockRate: OPUS.clockRate, channels: OPUS.channels, preferredPayloadType: OPUS.payloadType },
    ...[...Object.values(VIDEO_CODECS), H264_HIGH].map<RtpCodecCapability>(({ payloadType, ...codec }) => ({
        kind: 'video', preferredPayloadType: payloadType, ...codec
    }))
];

/**
 * What a client can receive, used for every consumer instead of the router's own capabilities.
 * The client builds its SDP from the codec alone: it signals no RTX stream and no header
 * extensions. So retransmissions go out as the original packets on the primary SSRC, which the
 * client's jitter buffer accepts, rather than on an RTX SSRC it drops; and no extension bytes,
 * transport-cc sequence numbers or bandwidth probation padding are sent that nobody reads.
 */
export function getClientRtpCapabilities(routerCapabilities: RtpCapabilities, nack = true): RtpCapabilities {
    return {
        codecs: (routerCapabilities.codecs ?? [])
            .filter(codec => !/\/rtx$/i.test(codec.mimeType))
            .map(codec => ({
                ...codec,
                rtcpFeedback: (codec.rtcpFeedback ?? []).filter(fb =>
                    fb.type === 'ccm' || (fb.type === 'nack' && (nack || fb.parameter === 'pli')))
            })),
        headerExtensions: []
    };
}

/**
 * How a new track follows the media settings of its session. The coordinator sends them with
 * every track; a field it leaves out keeps the value used before there were settings.
 */
export interface OutboundSettings {
    /** The video codec, video/VP8, video/H264 or video/AV1; empty for the usual one of the source. */
    mimeType?: string;
    /** The SFU asks the client for lost video packets again. Needs {@link rtx}: the client resends only on RTX. */
    nack?: boolean;
    rtx?: boolean;
    keyFrameRequestDelayMs?: number;
    /** Opus in-band FEC. */
    fec?: boolean;
    /** Opus DTX of a voice; the sound of a screen never has it. */
    dtx?: boolean;
}

export const DEFAULT_OUTBOUND_SETTINGS: Required<OutboundSettings> = {
    mimeType: '',
    nack: true,
    rtx: true,
    keyFrameRequestDelayMs: 1000,
    fec: true,
    dtx: true
};

export interface MediaProfile {
    kind: MediaKind;
    codec: RtpCodecParameters;
    /**
     * Whether the client retransmits lost packets of this track on a separate RTX stream, with the
     * payload type and SSRC it offered.
     */
    rtx: boolean;
    /** Key frame requests within this many ms of the previous one are merged; 0 for audio. */
    keyFrameRequestDelay: number;
}

const DEFAULT_VIDEO_CODECS: Partial<Record<MediaSourceType, RtpCodecParameters>> = {
    [MediaSourceType.Camera]: VP8,
    [MediaSourceType.Screen]: H264
};

function videoCodec(source: MediaSourceType, mimeType: string): RtpCodecParameters {
    const codec = mimeType ? VIDEO_CODECS[mimeType.toLowerCase()] : DEFAULT_VIDEO_CODECS[source];
    if (!codec)
        throw new Error(`Video codec ${mimeType || 'of this source'} is not supported`);

    // A camera is motion, which VP8 is told; H.264 takes no such hint
    return source === MediaSourceType.Camera && codec === VP8
        ? { ...VP8, parameters: { 'content-hint': 'motion', 'sharpness': 3 } }
        : codec;
}

/** The payload type the router gives the RTX stream of a codec. */
export function getRtxPayloadType(routerCapabilities: RtpCapabilities, codec: RtpCodecParameters): number | undefined {
    return (routerCapabilities.codecs ?? []).find(capability =>
        /\/rtx$/i.test(capability.mimeType) && capability.parameters?.['apt'] === codec.payloadType)?.preferredPayloadType;
}

/** The codec a client sends for this source and media type, as the settings of the track ask. */
export function getMediaProfile(source: MediaSourceType, type: MediaType, settings: OutboundSettings = {}): MediaProfile {
    if (type === MediaType.Tunnel)
        throw new Error('Tunnel mode is not supported in this SFU version');

    const resolved = { ...DEFAULT_OUTBOUND_SETTINGS, ...settings };

    if (type === MediaType.Video && (source === MediaSourceType.Camera || source === MediaSourceType.Screen)) {
        // Without RTX the client does not resend, so a NACK of the SFU would go unanswered
        const repaired = resolved.nack && resolved.rtx;
        return {
            kind: 'video',
            codec: {
                ...videoCodec(source, resolved.mimeType),
                rtcpFeedback: repaired
                    ? [NACK_FEEDBACK, ...PLI_FIR_FEEDBACK, TRANSPORT_CC_FEEDBACK]
                    : [...PLI_FIR_FEEDBACK, TRANSPORT_CC_FEEDBACK]
            },
            rtx: repaired,
            keyFrameRequestDelay: resolved.keyFrameRequestDelayMs
        };
    }

    if (type === MediaType.Audio && source === MediaSourceType.Microphone) {
        return {
            kind: 'audio',
            codec: {
                ...OPUS,
                parameters: { 'useinbandfec': resolved.fec ? 1 : 0, 'usedtx': resolved.dtx ? 1 : 0, 'minptime': 10, 'ptime': 20 },
                rtcpFeedback: [TRANSPORT_CC_FEEDBACK]
            },
            rtx: false,
            keyFrameRequestDelay: 0
        };
    }

    if (type === MediaType.Audio && source === MediaSourceType.Screen) {
        return {
            kind: 'audio',
            codec: {
                ...OPUS,
                parameters: { 'useinbandfec': resolved.fec ? 1 : 0, 'usedtx': 0, 'stereo': 1, 'ptime': 20 },
                rtcpFeedback: [TRANSPORT_CC_FEEDBACK]
            },
            rtx: false,
            keyFrameRequestDelay: 0
        };
    }

    throw new Error('Current media source type and media is not supported');
}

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

const TRANSPORT_CC_URI = 'http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01';

function parseFormatParameters(line: string | undefined): Record<string, string> {
    const result: Record<string, string> = {};
    for (const part of (line ?? '').split(';')) {
        const at = part.indexOf('=');
        if (at > 0)
            result[part.slice(0, at).trim().toLowerCase()] = part.slice(at + 1).trim();
    }
    return result;
}

/**
 * Constrained Baseline: profile_idc 0x42 with constraint_set1 (RFC 6184, 8.1). 42e01f, 42c01f and
 * 4240xx are all of it; 42001f is Baseline.
 */
function isConstrainedBaseline(profileLevelId: string | undefined): boolean {
    if (!profileLevelId || profileLevelId.length !== 6)
        return false;
    const profileIdc = parseInt(profileLevelId.slice(0, 2), 16);
    const iop = parseInt(profileLevelId.slice(2, 4), 16);
    return profileIdc === 0x42 && (iop & 0x40) !== 0;
}

/** High: profile_idc 0x64, any constraints and level. */
function isHigh(profileLevelId: string | undefined): boolean {
    return !!profileLevelId && profileLevelId.length === 6 && parseInt(profileLevelId.slice(0, 2), 16) === 0x64;
}

type H264Fit = 'high' | 'baseline' | undefined;

function h264Fit(offered: OfferedCodec, codec: RtpCodecParameters): H264Fit {
    const parameters = parseFormatParameters(offered.parameters);
    if (parameters['packetization-mode'] !== String(codec.parameters?.['packetization-mode'] ?? 0))
        return undefined;
    const profileLevelId = parameters['profile-level-id']?.toLowerCase();
    return isHigh(profileLevelId) ? 'high' : isConstrainedBaseline(profileLevelId) ? 'baseline' : undefined;
}

function fits(offered: OfferedCodec, codec: RtpCodecParameters): boolean {
    if (offered.mimeType.toLowerCase() !== codec.mimeType.toLowerCase() || offered.clockRate !== codec.clockRate)
        return false;

    if (codec.mimeType.toLowerCase() === 'audio/opus')
        return (offered.channels ?? 0) === (codec.channels ?? 2);

    if (codec.mimeType.toLowerCase() === 'video/h264')
        return h264Fit(offered, codec) !== undefined;

    return true;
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

    // H.264 in the profile the client encodes: High where it asks for it and offers it, otherwise
    // Constrained Baseline
    const isH264 = profile.codec.mimeType.toLowerCase() === 'video/h264';
    const fitsInOrder: H264Fit[] = isH264 ? (offer.h264High ? ['high', 'baseline'] : ['baseline']) : [undefined];
    const offered = fitsInOrder
        .map(fit => offer.codecs.find(candidate => fits(candidate, profile.codec) && (!isH264 || h264Fit(candidate, profile.codec) === fit)))
        .find(candidate => candidate !== undefined);
    if (!offered)
        throw new UnsupportedMediaError(`None of the offered codecs is ${profile.codec.mimeType}`);

    // As plain High (6400): mediasoup reads 640c as Constrained High, another profile
    const base: RtpCodecParameters = isH264 && h264Fit(offered, profile.codec) === 'high'
        ? { ...profile.codec, parameters: { ...H264_HIGH.parameters } }
        : profile.codec;

    const rtxPayloadType = profile.rtx && offer.rtxSsrc && offered.rtxPayloadType ? offered.rtxPayloadType : undefined;
    const codec: RtpCodecParameters = {
        ...base,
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
