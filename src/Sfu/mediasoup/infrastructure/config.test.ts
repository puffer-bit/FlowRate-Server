import assert from 'node:assert/strict';
import test from 'node:test';
import { loadConfig, type HostResolver } from './config.js';

const KEYS = ['RTC_LISTEN_IP', 'RTC_ANNOUNCED_IPS', 'RTC_ANNOUNCED_IP', 'RTC_PORT', 'MEDIASOUP_WORKERS'];

async function withEnv<T>(env: Record<string, string>, run: () => Promise<T>): Promise<T> {
    const saved = Object.fromEntries(KEYS.map(k => [k, process.env[k]]));
    for (const k of KEYS) delete process.env[k];
    Object.assign(process.env, env);
    try {
        return await run();
    } finally {
        for (const k of KEYS) {
            const value = saved[k];
            if (value === undefined) delete process.env[k];
            else process.env[k] = value;
        }
    }
}

const fast = { resolveAttempts: 3, resolveDelayMs: 1 };

test('An IP is announced as given, without resolving', async () => {
    const resolver: HostResolver = async () => assert.fail('an IP must not be resolved');
    const config = await withEnv({ RTC_LISTEN_IP: '0.0.0.0', RTC_ANNOUNCED_IPS: '203.0.113.10' },
        () => loadConfig({ resolver, ...fast }));
    assert.deepEqual(config.rtc.endpoints, [{ listenIp: '0.0.0.0', announcedIp: '203.0.113.10', port: 4433 }]);
});

test('A host name is resolved to an address of the listen family, keeping port and listen address', async () => {
    const asked: [string, number][] = [];
    const resolver: HostResolver = async (host, family) => {
        asked.push([host, family]);
        return '72.56.0.164';
    };
    const config = await withEnv(
        { RTC_LISTEN_IP: '0.0.0.0', RTC_ANNOUNCED_IPS: 'sfu.example.com,sfu.example.com:4434@127.0.0.1' },
        () => loadConfig({ resolver, ...fast }));
    assert.deepEqual(asked, [['sfu.example.com', 4], ['sfu.example.com', 4]]);
    assert.deepEqual(config.rtc.endpoints, [
        { listenIp: '0.0.0.0', announcedIp: '72.56.0.164', port: 4433 },
        { listenIp: '127.0.0.1', announcedIp: '72.56.0.164', port: 4434 }
    ]);
});

test('A failing lookup is retried before giving up', async () => {
    let calls = 0;
    const resolver: HostResolver = async () => {
        if (++calls < 3) throw new Error('EAI_AGAIN');
        return '198.51.100.7';
    };
    const config = await withEnv({ RTC_LISTEN_IP: '0.0.0.0', RTC_ANNOUNCED_IPS: 'sfu.example.com' },
        () => loadConfig({ resolver, ...fast }));
    assert.equal(calls, 3);
    assert.equal(config.rtc.endpoints[0].announcedIp, '198.51.100.7');
});

test('A name that never resolves stops the start with the name in the error', async () => {
    let calls = 0;
    const resolver: HostResolver = async () => {
        calls++;
        throw new Error('ENOTFOUND');
    };
    await withEnv({ RTC_LISTEN_IP: '0.0.0.0', RTC_ANNOUNCED_IPS: 'missing.example.com' },
        () => assert.rejects(loadConfig({ resolver, ...fast }), /cannot resolve 'missing\.example\.com'.*ENOTFOUND/));
    assert.equal(calls, 3);
});

test('A name resolving to loopback or wildcard is refused', async () => {
    for (const ip of ['127.0.1.1', '0.0.0.0']) {
        await withEnv({ RTC_LISTEN_IP: '0.0.0.0', RTC_ANNOUNCED_IPS: 'myhost' },
            () => assert.rejects(loadConfig({ resolver: async () => ip, ...fast }), /myhost/));
    }
});

test('Invalid names and localhost are refused before any lookup', async () => {
    const resolver: HostResolver = async () => assert.fail('must not resolve');
    for (const entry of ['localhost', 'bad_name!', '1.2.3', '-x.example.com']) {
        await withEnv({ RTC_LISTEN_IP: '0.0.0.0', RTC_ANNOUNCED_IPS: entry },
            () => assert.rejects(loadConfig({ resolver, ...fast }), /must be an IP address or a host name/));
    }
});

test('Duplicates are found after resolving', async () => {
    await withEnv({ RTC_LISTEN_IP: '0.0.0.0', RTC_ANNOUNCED_IPS: '72.56.0.164,sfu.example.com' },
        () => assert.rejects(loadConfig({ resolver: async () => '72.56.0.164', ...fast }), /listed twice/));
});
