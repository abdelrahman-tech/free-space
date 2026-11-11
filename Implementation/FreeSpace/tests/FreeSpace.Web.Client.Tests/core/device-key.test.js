import assert from 'node:assert/strict';
import { createHash, createPublicKey, verify as nodeVerify } from 'node:crypto';
import { describe, it } from 'node:test';
import { IDBFactory } from 'fake-indexeddb';
import { base64ToBytes } from '../../../src/FreeSpace.Web/wwwroot/js/core/base64.js';
import {
  computeFingerprint, createIndexedDbStore, createMemoryStore, DeviceVault, openDeviceVault, describeThisDevice, generateDeviceKey, isValidRecord, signScanMessage,
  SIGNATURE_ALGORITHM, SIGNATURE_LENGTH,
} from '../../../src/FreeSpace.Web/wwwroot/js/core/device-key.js';
import { buildScanMessage } from '../../../src/FreeSpace.Web/wwwroot/js/core/scan-message.js';

const USER = '0f8fad5b-d9cb-469f-a165-70867728950e';
const OTHER_USER = '7c9e6679-7425-40de-944b-e07fc1f90ae7';
const DEVICE = '3f2504e0-4f89-11d3-9a0c-0305e82c3301';
const TOKEN = 'AbCdEfGh01234567_-xyz';
const nonce = (seed = 0) => Uint8Array.from({ length: 32 }, (_, i) => (i + seed) % 256);
const sha256Hex = (bytes) => createHash('sha256').update(bytes).digest('hex');

describe('computeFingerprint', () => {
  it('matches an independent SHA-256 implementation, in lower-case hex', async () => {
    const bytes = Uint8Array.from([1, 2, 3, 4, 5]);
    assert.equal(await computeFingerprint(bytes), sha256Hex(bytes));
  });
  it('is 64 lower-case hex characters', async () => assert.match(await computeFingerprint(Uint8Array.of(9)), /^[0-9a-f]{64}$/));
  it('is deterministic', async () => assert.equal(await computeFingerprint(Uint8Array.of(1, 2)), await computeFingerprint(Uint8Array.of(1, 2))));
  it('changes when a single byte changes', async () => assert.notEqual(await computeFingerprint(Uint8Array.of(1, 2)), await computeFingerprint(Uint8Array.of(1, 3))));
  it('rejects empty input', async () => assert.rejects(() => computeFingerprint(new Uint8Array(0)), TypeError));
  it('rejects non-Uint8Array input such as arrays, strings and ArrayBuffers', async () => {
    for (const bad of [[1, 2], 'abc', new ArrayBuffer(4), null, undefined]) await assert.rejects(() => computeFingerprint(bad), TypeError);
  });
});

describe('generateDeviceKey', () => {
  it('creates a non-extractable private key that can only sign', async () => {
    const { privateKey } = await generateDeviceKey();
    assert.equal(privateKey.type, 'private');
    assert.equal(privateKey.extractable, false);
    assert.deepEqual(privateKey.usages, ['sign']);
  });
  it('refuses to export the private key in any format', async () => {
    const { privateKey } = await generateDeviceKey();
    for (const format of ['pkcs8', 'jwk']) await assert.rejects(() => crypto.subtle.exportKey(format, privateKey), format);
  });
  it('exports a 91-byte P-256 SPKI public key', async () => {
    const { publicKeySpki } = await generateDeviceKey();
    assert.equal(publicKeySpki.length, 91);
    assert.equal(publicKeySpki[0], 0x30);
    createPublicKey({ key: Buffer.from(publicKeySpki), format: 'der', type: 'spki' }); // throws if the server's parser would too
  });
  it('base64 of the SPKI round-trips to the same bytes', async () => {
    const { publicKeySpki, publicKeyBase64 } = await generateDeviceKey();
    assert.deepEqual(base64ToBytes(publicKeyBase64), publicKeySpki);
  });
  it('computes the same fingerprint the server computes (hex SHA-256 of the DER bytes)', async () => {
    const { publicKeySpki, fingerprint } = await generateDeviceKey();
    assert.equal(fingerprint, sha256Hex(publicKeySpki));
  });
  it('produces a different key every time', async () => {
    const [first, second] = [await generateDeviceKey(), await generateDeviceKey()];
    assert.notEqual(first.fingerprint, second.fingerprint);
  });
  it('fails clearly when WebCrypto is unavailable (an insecure http:// page has no crypto.subtle)', async () => {
    const original = Object.getOwnPropertyDescriptor(globalThis, 'crypto');
    Object.defineProperty(globalThis, 'crypto', { value: { }, configurable: true });
    try {
      await assert.rejects(() => generateDeviceKey(), /cannot create device keys/);
    } finally {
      Object.defineProperty(globalThis, 'crypto', original);
    }
    assert.ok((await generateDeviceKey()).publicKeySpki.length === 91, 'the real crypto object must be restored');
  });
});

describe('signScanMessage', () => {
  const verifyWithWebCrypto = async (publicKeySpki, signature, message) => {
    const key = await crypto.subtle.importKey('spki', publicKeySpki, { name: 'ECDSA', namedCurve: 'P-256' }, false, ['verify']);
    return crypto.subtle.verify(SIGNATURE_ALGORITHM, key, signature, message);
  };
  it('returns 64 bytes', async () => {
    const { privateKey } = await generateDeviceKey();
    assert.equal((await signScanMessage({ privateKey, nonce: nonce(), qrToken: TOKEN, deviceId: DEVICE })).length, SIGNATURE_LENGTH);
  });
  it('verifies over exactly the bytes the server rebuilds', async () => {
    const { privateKey, publicKeySpki } = await generateDeviceKey();
    const signature = await signScanMessage({ privateKey, nonce: nonce(), qrToken: TOKEN, deviceId: DEVICE });
    assert.equal(await verifyWithWebCrypto(publicKeySpki, signature, buildScanMessage(nonce(), TOKEN, DEVICE)), true);
  });
  it('is accepted by an independent verifier (Node/OpenSSL, IEEE P1363) just as the server (.NET) will verify it', async () => {
    const { privateKey, publicKeySpki } = await generateDeviceKey();
    const signature = await signScanMessage({ privateKey, nonce: nonce(), qrToken: TOKEN, deviceId: DEVICE });
    const publicKey = createPublicKey({ key: Buffer.from(publicKeySpki), format: 'der', type: 'spki' });
    assert.equal(nodeVerify('sha256', buildScanMessage(nonce(), TOKEN, DEVICE), { key: publicKey, dsaEncoding: 'ieee-p1363' }, signature), true);
  });
  it('is bound to the nonce, the token and the device id', async () => {
    const { privateKey, publicKeySpki } = await generateDeviceKey();
    const signature = await signScanMessage({ privateKey, nonce: nonce(), qrToken: TOKEN, deviceId: DEVICE });
    assert.equal(await verifyWithWebCrypto(publicKeySpki, signature, buildScanMessage(nonce(1), TOKEN, DEVICE)), false);
    assert.equal(await verifyWithWebCrypto(publicKeySpki, signature, buildScanMessage(nonce(), `${TOKEN}x`, DEVICE)), false);
    assert.equal(await verifyWithWebCrypto(publicKeySpki, signature, buildScanMessage(nonce(), TOKEN, OTHER_USER)), false);
  });
  it('does not verify under a different key or after a bit flip', async () => {
    const [first, second] = [await generateDeviceKey(), await generateDeviceKey()];
    const signature = await signScanMessage({ privateKey: first.privateKey, nonce: nonce(), qrToken: TOKEN, deviceId: DEVICE });
    const message = buildScanMessage(nonce(), TOKEN, DEVICE);
    assert.equal(await verifyWithWebCrypto(second.publicKeySpki, signature, message), false);
    const flipped = Uint8Array.from(signature);
    flipped[10] ^= 1;
    assert.equal(await verifyWithWebCrypto(first.publicKeySpki, flipped, message), false);
  });
  it('is randomized: two signatures over the same message differ but both verify', async () => {
    const { privateKey, publicKeySpki } = await generateDeviceKey();
    const input = { privateKey, nonce: nonce(), qrToken: TOKEN, deviceId: DEVICE };
    const [a, b] = [await signScanMessage(input), await signScanMessage(input)];
    assert.notDeepEqual(a, b);
    const message = buildScanMessage(nonce(), TOKEN, DEVICE);
    assert.equal(await verifyWithWebCrypto(publicKeySpki, a, message), true);
    assert.equal(await verifyWithWebCrypto(publicKeySpki, b, message), true);
  });
  it('rejects a missing key and a public key', async () => {
    const { publicKeySpki } = await generateDeviceKey();
    const publicKey = await crypto.subtle.importKey('spki', publicKeySpki, { name: 'ECDSA', namedCurve: 'P-256' }, true, ['verify']);
    await assert.rejects(() => signScanMessage({ privateKey: null, nonce: nonce(), qrToken: TOKEN, deviceId: DEVICE }), TypeError);
    await assert.rejects(() => signScanMessage({ privateKey: publicKey, nonce: nonce(), qrToken: TOKEN, deviceId: DEVICE }), TypeError);
  });
  it('rejects inputs the server would reject, before signing anything', async () => {
    const { privateKey } = await generateDeviceKey();
    await assert.rejects(() => signScanMessage({ privateKey, nonce: new Uint8Array(15), qrToken: TOKEN, deviceId: DEVICE }), RangeError);
    await assert.rejects(() => signScanMessage({ privateKey, nonce: nonce(), qrToken: '', deviceId: DEVICE }));
    await assert.rejects(() => signScanMessage({ privateKey, nonce: nonce(), qrToken: TOKEN, deviceId: '00000000-0000-0000-0000-000000000000' }), TypeError);
  });
});

const userAgentCases = [
    ['Chrome on Android', 'Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Mobile Safari/537.36'],
    ['Safari on iPhone', 'Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1'],
    ['Chrome on iPhone', 'Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) CriOS/130.0.6723.37 Mobile/15E148 Safari/604.1'],
    ['Firefox on Android', 'Mozilla/5.0 (Android 14; Mobile; rv:131.0) Gecko/131.0 Firefox/131.0'],
    ['Edge on Windows', 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36 Edg/130.0.0.0'],
    ['Samsung Internet on Android', 'Mozilla/5.0 (Linux; Android 14; SM-S918B) AppleWebKit/537.36 (KHTML, like Gecko) SamsungBrowser/25.0 Chrome/121.0.0.0 Mobile Safari/537.36'],
    ['Opera on Windows', 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36 OPR/114.0.0.0'],
    ['Safari on iPad', 'Mozilla/5.0 (iPad; CPU OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1'],
    ['Firefox on Linux', 'Mozilla/5.0 (X11; Linux x86_64; rv:131.0) Gecko/20100101 Firefox/131.0'],
    ['Safari on Mac', 'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Safari/605.1.15'],
];

describe('describeThisDevice: browsers', () => {
  for (const [expected, agent] of userAgentCases.slice(0, 6)) it(`recognises ${expected}`, () => assert.equal(describeThisDevice(agent), expected));
});

describe('describeThisDevice: other systems and fallbacks', () => {
  for (const [expected, agent] of userAgentCases.slice(6)) it(`recognises ${expected}`, () => assert.equal(describeThisDevice(agent), expected));
  it('falls back for empty, whitespace and non-string input', () => {
    for (const bad of ['', '   ', null, undefined, 7]) assert.equal(describeThisDevice(bad), 'Unknown device');
  });
  it('falls back for an unrecognised agent', () => assert.equal(describeThisDevice('curl/8.0'), 'Unknown device'));
  it('names just the system or just the browser when only one is known', () => {
    assert.equal(describeThisDevice('SomeApp (Android 14)'), 'Android');
    assert.equal(describeThisDevice('Firefox/131.0'), 'Firefox');
  });
  it('never exceeds the 100-character label limit', () => assert.ok(describeThisDevice(`Chrome/1 Android ${'x'.repeat(5000)}`).length <= 100));
});

describe('createMemoryStore', () => {
  it('stores, reads, overwrites and deletes', async () => {
    const store = createMemoryStore();
    await store.set('k', { a: 1 });
    assert.deepEqual(await store.get('k'), { a: 1 });
    await store.set('k', { a: 2 });
    assert.deepEqual(await store.get('k'), { a: 2 });
    await store.delete('k');
    assert.equal(await store.get('k'), undefined);
  });
  it('returns undefined for a missing key and tolerates deleting one', async () => {
    const store = createMemoryStore();
    assert.equal(await store.get('nope'), undefined);
    await store.delete('nope');
  });
  it('keeps a copy, so later changes to the original do not leak in', async () => {
    const store = createMemoryStore();
    const value = { list: [1] };
    await store.set('k', value);
    value.list.push(2);
    assert.deepEqual((await store.get('k')).list, [1]);
  });
  it('reports that it is not persistent', () => assert.equal(createMemoryStore().persistent, false));
  it('can hold a non-extractable CryptoKey', async () => {
    const store = createMemoryStore();
    const { privateKey } = await generateDeviceKey();
    await store.set('k', { privateKey });
    assert.equal((await store.get('k')).privateKey.type, 'private');
  });
});

describe('createIndexedDbStore', () => {
  it('fails clearly when IndexedDB does not exist', () => assert.throws(() => createIndexedDbStore({ indexedDB: undefined }), /IndexedDB is not available/));
  it('stores, reads, overwrites and deletes', async () => {
    const store = createIndexedDbStore({ indexedDB: new IDBFactory() });
    assert.equal(await store.get('k'), undefined);
    await store.set('k', { a: 1 });
    await store.set('k', { a: 2 });
    assert.deepEqual(await store.get('k'), { a: 2 });
    await store.delete('k');
    assert.equal(await store.get('k'), undefined);
  });
  it('keeps data across store instances on the same database (a page reload)', async () => {
    const factory = new IDBFactory();
    await createIndexedDbStore({ indexedDB: factory }).set('k', { survived: true });
    assert.deepEqual(await createIndexedDbStore({ indexedDB: factory }).get('k'), { survived: true });
  });
  it('keeps different database names apart', async () => {
    const factory = new IDBFactory();
    await createIndexedDbStore({ indexedDB: factory, databaseName: 'one' }).set('k', 1);
    assert.equal(await createIndexedDbStore({ indexedDB: factory, databaseName: 'two' }).get('k'), undefined);
  });
  it('round-trips a non-extractable private key that can still sign afterwards', async () => {
    const store = createIndexedDbStore({ indexedDB: new IDBFactory() });
    const { privateKey, publicKeySpki } = await generateDeviceKey();
    await store.set('k', { privateKey });
    const loaded = (await store.get('k')).privateKey;
    assert.equal(loaded.extractable, false);
    const signature = await signScanMessage({ privateKey: loaded, nonce: nonce(), qrToken: TOKEN, deviceId: DEVICE });
    const publicKey = createPublicKey({ key: Buffer.from(publicKeySpki), format: 'der', type: 'spki' });
    assert.equal(nodeVerify('sha256', buildScanMessage(nonce(), TOKEN, DEVICE), { key: publicKey, dsaEncoding: 'ieee-p1363' }, signature), true);
  });
  it('handles many concurrent writes to different keys', async () => {
    const store = createIndexedDbStore({ indexedDB: new IDBFactory() });
    await Promise.all(Array.from({ length: 25 }, (_, i) => store.set(`k${i}`, i)));
    assert.equal(await store.get('k24'), 24);
    assert.equal(await store.get('k0'), 0);
  });
  it('rejects instead of hanging when the database cannot be opened', async () => {
    const failing = { open() { const request = {}; queueMicrotask(() => { request.error = new Error('denied'); request.onerror?.(); }); return request; } };
    await assert.rejects(() => createIndexedDbStore({ indexedDB: failing }).get('k'), /denied/);
  });
  it('reports that it is persistent', () => assert.equal(createIndexedDbStore({ indexedDB: new IDBFactory() }).persistent, true));
});

describe('isValidRecord', () => {
  const goodRecord = async () => {
    const generated = await generateDeviceKey();
    return { version: 1, userId: USER, deviceId: null, privateKey: generated.privateKey, publicKeyBase64: generated.publicKeyBase64, fingerprint: generated.fingerprint, label: 'x', createdAt: 'now' };
  };
  it('accepts a fresh, unregistered record', async () => assert.equal(isValidRecord(await goodRecord(), USER), true));
  it('accepts a registered record', async () => assert.equal(isValidRecord({ ...(await goodRecord()), deviceId: DEVICE }, USER), true));
  it('rejects null, primitives and arrays-as-records', () => {
    for (const bad of [null, undefined, 'x', 5, []]) assert.equal(isValidRecord(bad, USER), false);
  });
  it('rejects another version or another user', async () => {
    assert.equal(isValidRecord({ ...(await goodRecord()), version: 2 }, USER), false);
    assert.equal(isValidRecord(await goodRecord(), OTHER_USER), false);
  });
  it('rejects a nil, malformed or non-string device id', async () => {
    for (const deviceId of ['00000000-0000-0000-0000-000000000000', 'abc', 5, undefined]) assert.equal(isValidRecord({ ...(await goodRecord()), deviceId }, USER), false, String(deviceId));
  });
  it('rejects a missing, public or wrong-algorithm key', async () => {
    const record = await goodRecord();
    assert.equal(isValidRecord({ ...record, privateKey: null }, USER), false);
    assert.equal(isValidRecord({ ...record, privateKey: { type: 'public', algorithm: { name: 'ECDSA' } } }, USER), false);
    assert.equal(isValidRecord({ ...record, privateKey: { type: 'private', algorithm: { name: 'RSA-PSS' } } }, USER), false);
  });
  it('rejects a bad fingerprint or an empty public key', async () => {
    const record = await goodRecord();
    for (const fingerprint of ['', 'ABC', 'G'.repeat(64), record.fingerprint.toUpperCase(), 5]) assert.equal(isValidRecord({ ...record, fingerprint }, USER), false, String(fingerprint));
    assert.equal(isValidRecord({ ...record, publicKeyBase64: '' }, USER), false);
  });
});

describe('DeviceVault: keys and loading', () => {
  const newVault = () => new DeviceVault(createMemoryStore());
  it('requires a usable store', () => {
    for (const bad of [null, undefined, {}, { get() {}, set() {} }]) assert.throws(() => new DeviceVault(bad), TypeError);
  });
  it('keys records by lower-case user id and rejects anything that is not a GUID', () => {
    assert.equal(DeviceVault.keyFor(USER.toUpperCase()), `device:${USER}`);
    for (const bad of ['', 'x', null, undefined, '00000000-0000-0000-0000-000000000000']) assert.throws(() => DeviceVault.keyFor(bad), TypeError);
  });
  it('returns null when nothing is stored', async () => assert.equal(await newVault().load(USER), null));
  it('creates an unregistered key and loads it back', async () => {
    const vault = newVault();
    const created = await vault.createKey(USER, 'Chrome on Android');
    assert.equal(created.deviceId, null);
    assert.equal(created.label, 'Chrome on Android');
    const loaded = await vault.load(USER);
    assert.equal(loaded.fingerprint, created.fingerprint);
    assert.equal(loaded.privateKey.extractable, false);
  });
  it('trims the label and cuts it to 100 characters', async () => {
    const vault = newVault();
    assert.equal((await vault.createKey(USER, '  Pixel  ')).label, 'Pixel');
    assert.equal((await vault.createKey(USER, 'x'.repeat(300))).label.length, 100);
    assert.equal((await vault.createKey(USER, null)).label, '');
  });
  it('reports whether keys survive a reload', () => {
    assert.equal(new DeviceVault(createMemoryStore()).persistent, false);
    assert.equal(new DeviceVault(createIndexedDbStore({ indexedDB: new IDBFactory() })).persistent, true);
  });
  it('records the creation time from the supplied clock', async () => {
    const record = await newVault().createKey(USER, 'x', { now: () => new Date('2026-11-07T10:00:00Z') });
    assert.equal(record.createdAt, '2026-11-07T10:00:00.000Z');
  });
});

describe('DeviceVault: registration and cleanup', () => {
  const newVault = () => new DeviceVault(createMemoryStore());
  it('attaches the server id (lower-cased) and keeps the same key', async () => {
    const vault = newVault();
    const created = await vault.createKey(USER, 'x');
    const updated = await vault.attachDeviceId(USER, DEVICE.toUpperCase());
    assert.equal(updated.deviceId, DEVICE);
    assert.equal((await vault.load(USER)).fingerprint, created.fingerprint);
  });
  it('refuses to attach a bad id or to attach when there is no key', async () => {
    const vault = newVault();
    await assert.rejects(() => vault.attachDeviceId(USER, DEVICE), /no local device key/);
    await vault.createKey(USER, 'x');
    for (const bad of ['', 'abc', null, '00000000-0000-0000-0000-000000000000']) await assert.rejects(() => vault.attachDeviceId(USER, bad), TypeError);
  });
  it('keeps users in the same browser separate', async () => {
    const vault = newVault();
    const mine = await vault.createKey(USER, 'x');
    assert.equal(await vault.load(OTHER_USER), null);
    const theirs = await vault.createKey(OTHER_USER, 'y');
    assert.notEqual(theirs.fingerprint, mine.fingerprint);
    assert.equal((await vault.load(USER)).fingerprint, mine.fingerprint);
  });
  it('removes a record', async () => {
    const vault = newVault();
    await vault.createKey(USER, 'x');
    await vault.remove(USER);
    assert.equal(await vault.load(USER), null);
  });
  it('treats a damaged record as absent and deletes it', async () => {
    const store = createMemoryStore();
    await store.set(DeviceVault.keyFor(USER), { version: 1, userId: USER, deviceId: 'garbage' });
    const vault = new DeviceVault(store);
    assert.equal(await vault.load(USER), null);
    assert.equal(await store.get(DeviceVault.keyFor(USER)), undefined);
  });
  it('works end to end on IndexedDB: create, register, reload, sign', async () => {
    const factory = new IDBFactory();
    const first = new DeviceVault(createIndexedDbStore({ indexedDB: factory }));
    await first.createKey(USER, 'Phone');
    await first.attachDeviceId(USER, DEVICE);
    const reloaded = await new DeviceVault(createIndexedDbStore({ indexedDB: factory })).load(USER);
    assert.equal(reloaded.deviceId, DEVICE);
    const signature = await signScanMessage({ privateKey: reloaded.privateKey, nonce: nonce(), qrToken: TOKEN, deviceId: DEVICE });
    assert.equal(signature.length, 64);
  });
});

describe('openDeviceVault', () => {
  it('uses IndexedDB when it works', async () => assert.equal((await openDeviceVault({ indexedDB: new IDBFactory() })).persistent, true));
  it('falls back to memory when IndexedDB does not exist', async () => assert.equal((await openDeviceVault({ indexedDB: undefined })).persistent, false));
  it('falls back to memory when opening fails', async () => {
    const failing = { open() { const request = {}; queueMicrotask(() => { request.error = new Error('denied'); request.onerror?.(); }); return request; } };
    assert.equal((await openDeviceVault({ indexedDB: failing })).persistent, false);
  });
  it('gives a working vault in both cases', async () => {
    for (const indexedDB of [new IDBFactory(), undefined]) {
      const vault = await openDeviceVault({ indexedDB });
      await vault.createKey(USER, 'x');
      assert.notEqual(await vault.load(USER), null);
    }
  });
  it('keeps data between two openings of the same IndexedDB', async () => {
    const factory = new IDBFactory();
    await (await openDeviceVault({ indexedDB: factory })).createKey(USER, 'x');
    assert.notEqual(await (await openDeviceVault({ indexedDB: factory })).load(USER), null);
  });
});
