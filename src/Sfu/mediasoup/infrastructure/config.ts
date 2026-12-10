import 'dotenv/config';
import { isIP } from 'net';
import { lookup } from 'dns/promises';
import { availableParallelism } from 'os';
import type { WorkerLogLevel } from 'mediasoup/types';
import { readAuth, type SfuAuth } from './auth.js';

export interface RtcEndpoint {
    listenIp: string;
    announcedIp: string;
    port: number;
}

export interface SfuConfig {
    /** Address the gRPC API listens on, e.g. 0.0.0.0:50051. Only the server should reach it. */
    grpcBind: string;
    auth: SfuAuth | undefined;
    rtc: {
        endpoints: [RtcEndpoint, ...RtcEndpoint[]];
    };
    logLevel: WorkerLogLevel;
    workers: number;
}

/** Resolves a host name of RTC_ANNOUNCED_IPS to one address of the given family (4 or 6). */
export type HostResolver = (host: string, family: 4 | 6) => Promise<string>;

const defaultResolver: HostResolver = async (host, family) => (await lookup(host, { family })).address;

const RESOLVE_ATTEMPTS = 5;
const RESOLVE_DELAY_MS = 2000;

/** An entry as written: the announced address may still be a host name. */
interface EndpointEntry {
    entry: string;
    listenIp: string;
    host: string;
    port: number;
}

const LOG_LEVELS: WorkerLogLevel[] = ['debug', 'warn', 'error', 'none'];

function readPort(name: string, fallback: number): number {
    const raw = process.env[name];
    if (raw === undefined || raw === '') return fallback;

    const port = Number(raw);
    if (!Number.isInteger(port) || port < 1 || port > 65535)
        throw new Error(`${name} must be a port number (1-65535), got '${raw}'`);
    return port;
}

function parsePort(name: string, raw: string): number {
    const port = Number(raw);
    if (!/^\d+$/.test(raw) || port < 1 || port > 65535)
        throw new Error(`${name} must be a port number (1-65535), got '${raw}'`);
    return port;
}

function isWildcardIp(ip: string): boolean {
    return ip === '0.0.0.0' || ip === '::';
}

function parseEndpoint(name: string, entry: string, defaultListenIp: string, defaultPort: number): EndpointEntry {
    let rest = entry;
    let listenIp = defaultListenIp;

    const at = rest.lastIndexOf('@');
    if (at >= 0) {
        listenIp = rest.slice(at + 1).trim();
        rest = rest.slice(0, at).trim();
        if (isIP(listenIp) === 0)
            throw new Error(`${name}: listen address in '${entry}' must be an IP address, got '${listenIp}'`);
    }

    let announcedIp = rest;
    let port = defaultPort;

    const bracketed = /^\[(.+)\](?::(.*))?$/.exec(rest);
    if (bracketed) {
        const [, ip = '', portText] = bracketed;
        announcedIp = ip;
        if (portText !== undefined)
            port = parsePort(`${name} ('${entry}')`, portText);
    } else if (rest.split(':').length === 2) {
        const colon = rest.indexOf(':');
        announcedIp = rest.slice(0, colon);
        port = parsePort(`${name} ('${entry}')`, rest.slice(colon + 1));
    }

    if (isIP(announcedIp) === 0 && !isHostName(announcedIp))
        throw new Error(`${name}: '${entry}' must be an IP address or a host name, optionally with :port and @listen-ip`);

    return { entry, listenIp, host: announcedIp, port };
}

function isHostName(value: string): boolean {
    return value.length <= 253 && value.toLowerCase() !== 'localhost'
        && /^(?=.*[a-z])[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*\.?$/i.test(value);
}

function isLoopbackIp(ip: string): boolean {
    return ip.startsWith('127.') || ip === '::1';
}

/** Checks an announced address, given or resolved, against its listen address. */
function toEndpoint(name: string, e: EndpointEntry, announcedIp: string): RtcEndpoint {
    const resolved = announcedIp === e.host ? '' : ` (resolved to ${announcedIp})`;
    if (isWildcardIp(announcedIp))
        throw new Error(`${name}: '${e.entry}'${resolved} cannot announce a wildcard address`);
    if (isIP(e.listenIp) !== isIP(announcedIp))
        throw new Error(`${name}: '${e.entry}'${resolved} mixes IPv4 and IPv6 between the announced and the listen address`);
    // A host name of the machine itself often maps to 127.0.1.1 in /etc/hosts, which no client can reach
    if (resolved && isLoopbackIp(announcedIp))
        throw new Error(`${name}: '${e.entry}' resolves to the loopback address ${announcedIp}; use the public name or IP`);
    return { listenIp: e.listenIp, announcedIp, port: e.port };
}

async function resolveHost(name: string, e: EndpointEntry, resolver: HostResolver,
                           attempts: number, delayMs: number): Promise<string> {
    const family = isIP(e.listenIp) === 6 ? 6 : 4;
    let lastError: unknown;
    for (let attempt = 1; attempt <= attempts; attempt++) {
        try {
            return await resolver(e.host, family);
        } catch (error) {
            lastError = error;
            if (attempt < attempts) {
                console.warn(`[Config] ${name}: cannot resolve '${e.host}' (attempt ${attempt}/${attempts}), retrying...`);
                await new Promise(r => setTimeout(r, delayMs));
            }
        }
    }
    const reason = lastError instanceof Error ? lastError.message : String(lastError);
    throw new Error(`${name}: cannot resolve '${e.host}' to an IPv${family} address: ${reason}`);
}

function bindingsConflict(a: RtcEndpoint, b: RtcEndpoint, workers: number): boolean {
    if (Math.abs(a.port - b.port) >= workers || isIP(a.listenIp) !== isIP(b.listenIp))
        return false;
    return a.listenIp === b.listenIp || isWildcardIp(a.listenIp) || isWildcardIp(b.listenIp);
}

async function readEndpoints(listenIp: string, defaultPort: number, workers: number, resolver: HostResolver,
                             attempts: number, delayMs: number): Promise<[RtcEndpoint, ...RtcEndpoint[]]> {
    const listName = 'RTC_ANNOUNCED_IPS';
    const legacyName = 'RTC_ANNOUNCED_IP';

    let name = listName;
    let raw = process.env[listName];
    if (!raw?.trim()) {
        name = legacyName;
        raw = process.env[legacyName];
    }

    const entries = (raw ?? '').split(',').map(e => e.trim()).filter(e => e.length > 0);
    if (entries.length === 0) {
        if (isWildcardIp(listenIp))
            throw new Error(`${listName} is required when RTC_LISTEN_IP is a wildcard address`);
        return [{ listenIp, announcedIp: listenIp, port: defaultPort }];
    }

    const parsed = entries.map(entry => parseEndpoint(name, entry, listenIp, defaultPort));
    const resolved: RtcEndpoint[] = [];
    for (const e of parsed) {
        if (isIP(e.host) !== 0) {
            resolved.push(toEndpoint(name, e, e.host));
            continue;
        }
        // Resolved once at start: when the address behind the name changes, restarting the SFU picks it up
        const ip = await resolveHost(name, e, resolver, attempts, delayMs);
        console.log(`[Config] ${name}: ${e.host} -> ${ip}`);
        resolved.push(toEndpoint(name, e, ip));
    }

    const [first, ...others] = resolved;
    if (!first)
        throw new Error(`${listName} is empty`);
    const endpoints: [RtcEndpoint, ...RtcEndpoint[]] = [first, ...others];

    for (const e of endpoints) {
        if (e.port + workers - 1 > 65535)
            throw new Error(`${name}: ports ${e.port}..${e.port + workers - 1} do not fit for ${workers} workers`);
    }

    for (const [i, b] of endpoints.entries()) {
        for (const a of endpoints.slice(0, i)) {
            if (a.announcedIp === b.announcedIp && a.port === b.port)
                throw new Error(`${name}: ${b.announcedIp}:${b.port} is listed twice`);
            if (bindingsConflict(a, b, workers))
                throw new Error(`${name}: ${a.announcedIp} and ${b.announcedIp} would both bind ` +
                    `${b.listenIp}:${b.port}; give them different ports or listen addresses ` +
                    `(each worker takes the next port, MEDIASOUP_WORKERS=${workers})`);
        }
    }

    return endpoints;
}

function readIp(name: string, fallback: string | undefined): string {
    const value = process.env[name] || fallback;
    if (!value)
        throw new Error(`${name} is required`);
    if (isIP(value) === 0)
        throw new Error(`${name} must be an IP address, got '${value}'`);
    return value;
}

function readWorkers(): number {
    const raw = process.env.MEDIASOUP_WORKERS;
    if (raw === undefined || raw === '') return 1;
    if (raw === 'auto') return availableParallelism();

    const count = Number(raw);
    if (!Number.isInteger(count) || count < 1 || count > 256)
        throw new Error(`MEDIASOUP_WORKERS must be 'auto' or a number (1-256), got '${raw}'`);
    return count;
}

export interface LoadConfigOptions {
    resolver?: HostResolver;
    resolveAttempts?: number;
    resolveDelayMs?: number;
}

/**
 * Reads the configuration from the environment. Host names in RTC_ANNOUNCED_IPS are resolved here, with a few
 * attempts; when they all fail the SFU does not start, and its container restarts it to try again.
 */
export async function loadConfig(options: LoadConfigOptions = {}): Promise<SfuConfig> {
    const grpcBind = process.env.GRPC_BIND || '127.0.0.1:50051';
    if (!/^.+:\d+$/.test(grpcBind))
        throw new Error(`GRPC_BIND must look like host:port, got '${grpcBind}'`);

    const listenIp = readIp('RTC_LISTEN_IP', '127.0.0.1');
    const workers = readWorkers();
    const endpoints = await readEndpoints(listenIp, readPort('RTC_PORT', 4433), workers,
        options.resolver ?? defaultResolver, options.resolveAttempts ?? RESOLVE_ATTEMPTS,
        options.resolveDelayMs ?? RESOLVE_DELAY_MS);

    const logLevel = (process.env.MEDIASOUP_LOG_LEVEL || 'error') as WorkerLogLevel;
    if (!LOG_LEVELS.includes(logLevel))
        throw new Error(`MEDIASOUP_LOG_LEVEL must be one of ${LOG_LEVELS.join(', ')}, got '${logLevel}'`);

    return {
        grpcBind,
        auth: readAuth(process.env.SFU_GRPC_USERNAME, process.env.SFU_GRPC_PASSWORD),
        rtc: { endpoints },
        logLevel,
        workers
    };
}
