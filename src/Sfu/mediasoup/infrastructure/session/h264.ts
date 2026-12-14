import type { RtpCodecParameters } from 'mediasoup/types';

function h264Codec(payloadType: number, profileLevelId: string) {
    return {
        mimeType: 'video/H264',
        clockRate: 90000,
        payloadType,
        parameters: {
            'packetization-mode': 1,
            'profile-level-id': profileLevelId,
            'level-asymmetry-allowed': 1
        }
    } satisfies RtpCodecParameters;
}

/** H.264 Constrained Baseline, what every decoder takes. */
export const H264 = h264Codec(102, '42e01f');

/**
 * H.264 High next to Constrained Baseline, at the highest level (5.2): libwebrtc offers High at 3.1
 * whatever it sends, and the level only tells a decoder what to be ready for.
 */
export const H264_HIGH = h264Codec(106, '640034');

export type H264Profile = 'high' | 'baseline';

/**
 * The profile of a profile-level-id (RFC 6184, 8.1), undefined for one the SFU does not take.
 * High is profile_idc 0x64 with any constraints and level. Constrained Baseline is profile_idc 0x42 with
 * constraint_set1: 42e01f, 42c01f and 4240xx are all of it; 42001f is Baseline.
 */
export function getH264Profile(profileLevelId: string | undefined): H264Profile | undefined {
    if (profileLevelId?.length !== 6)
        return undefined;

    const profileIdc = parseInt(profileLevelId.slice(0, 2), 16);
    const constraints = parseInt(profileLevelId.slice(2, 4), 16);
    if (profileIdc === 0x64)
        return 'high';
    return profileIdc === 0x42 && (constraints & 0x40) !== 0 ? 'baseline' : undefined;
}
