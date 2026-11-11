import assert from 'node:assert/strict';
import { createHash, createPublicKey, randomBytes, randomUUID, verify as nodeVerify } from 'node:crypto';
import { describe, it } from 'node:test';
import { ApiError } from '../../../src/FreeSpace.Web/wwwroot/js/core/api.js';
import { base64ToBytes, bytesToBase64 } from '../../../src/FreeSpace.Web/wwwroot/js/core/base64.js';
import { checkInWithDevice, CheckInOutcome, prepareDevice } from '../../../src/FreeSpace.Web/wwwroot/js/core/checkin-flow.js';
import { createMemoryStore, DeviceVault } from '../../../src/FreeSpace.Web/wwwroot/js/core/device-key.js';
import { buildScanMessage } from '../../../src/FreeSpace.Web/wwwroot/js/core/scan-message.js';

const USER = '0f8fad5b-d9cb-469f-a165-70867728950e';
const TOKEN = 'AbCdEfGh01234567_-xyz';

/** An in-memory stand-in for the real server rules: it stores public keys and verifies signatures with Node's OpenSSL. */
class FakeServer {
  devices = [];
  challenges = new Map();
  calls = { mine: 0, enroll: 0, challenge: 0, submit: 0 };
  failures = {};
  lostEnrollResponse = false;

  endpoints = {
    devices: {
      mine: async () => { this.calls.mine += 1; this.maybeFail('mine'); return this.devices.map((device) => ({ ...device })); },
      enroll: async ({ publicKey, label }) => {
        this.calls.enroll += 1;
        this.maybeFail('enroll');
        const fingerprint = createHash('sha256').update(base64ToBytes(publicKey)).digest('hex');
        if (this.devices.some((device) => device.keyFingerprint === fingerprint)) throw new ApiError({ status: 409, detail: 'This key is already registered.' });
        const device = { id: randomUUID(), label, keyFingerprint: fingerprint, publicKey, status: 'pending' };
        this.devices.push(device);
        if (this.lostEnrollResponse) { this.lostEnrollResponse = false; throw new ApiError({ status: 0, code: 'NETWORK' }); }
        return { ...device };
      },
      challenge: async (deviceId) => {
        this.calls.challenge += 1;
        this.maybeFail('challenge');
        const device = this.devices.find((candidate) => candidate.id === deviceId);
        if (!device) throw new ApiError({ status: 404, detail: 'Device not found.' });
        if (device.status !== 'approved') throw new ApiError({ status: 403, detail: 'This device is not approved.' });
        const challenge = { challengeId: randomUUID(), deviceId, nonce: bytesToBase64(randomBytes(32)) };
        this.challenges.set(challenge.challengeId, challenge);
        return challenge;
      },
    },
    checkIn: {
      submit: async ({ qrToken, deviceId, challengeId, signature }) => {
        this.calls.submit += 1;
        this.maybeFail('submit');
        const challenge = this.challenges.get(challengeId);
        if (!challenge || challenge.deviceId !== deviceId) throw new ApiError({ status: 400, detail: 'Unknown challenge.' });
        this.challenges.delete(challengeId); // single use
        const device = this.devices.find((candidate) => candidate.id === deviceId);
        const key = createPublicKey({ key: Buffer.from(base64ToBytes(device.publicKey)), format: 'der', type: 'spki' });
        const message = buildScanMessage(base64ToBytes(challenge.nonce), qrToken, deviceId);
        const bytes = base64ToBytes(signature);
        if (bytes.length !== 64 || !nodeVerify('sha256', message, { key, dsaEncoding: 'ieee-p1363' }, bytes)) throw new ApiError({ status: 403, detail: 'The signature is not valid.' });
        return { sessionId: randomUUID(), roomId: randomUUID(), roomCode: 'LH-1' };
      },
    },
  };

  maybeFail(name) {
    const failure = this.failures[name];
    if (failure) { if (!failure.once) delete this.failures[name]; throw failure.error; }
  }

  failNext(name, error) { this.failures[name] = { error, once: false }; }

  approveAll() { for (const device of this.devices) device.status = 'approved'; }
}

const setup = () => {
  const server = new FakeServer();
  const vault = new DeviceVault(createMemoryStore());
  const base = { vault, endpoints: server.endpoints, userId: USER, label: 'Chrome on Android' };
  return { server, vault, base };
};

describe('prepareDevice: registration states', () => {
  it('on the first visit creates a key, registers its public key and reports "awaiting approval"', async () => {
    const { server, vault, base } = setup();
    const result = await prepareDevice(base);
    assert.equal(result.outcome, CheckInOutcome.AwaitingApproval);
    assert.equal(server.calls.enroll, 1);
    assert.equal(server.devices[0].label, 'Chrome on Android');
    assert.equal((await vault.load(USER)).deviceId, server.devices[0].id);
  });
  it('registers the key it saved: the server-side fingerprint equals the local one', async () => {
    const { server, vault, base } = setup();
    await prepareDevice(base);
    assert.equal(server.devices[0].keyFingerprint, (await vault.load(USER)).fingerprint);
  });
  it('does not register again on later visits while pending', async () => {
    const { server, base } = setup();
    await prepareDevice(base);
    const again = await prepareDevice(base);
    assert.equal(again.outcome, CheckInOutcome.AwaitingApproval);
    assert.equal(server.calls.enroll, 1);
    assert.equal(server.devices.length, 1);
  });
  it('becomes ready once an administrator approves it', async () => {
    const { server, base } = setup();
    await prepareDevice(base);
    server.approveAll();
    assert.equal((await prepareDevice(base)).outcome, CheckInOutcome.Ready);
  });
  it('reports a revoked device and keeps the local record', async () => {
    const { server, vault, base } = setup();
    await prepareDevice(base);
    server.devices[0].status = 'revoked';
    assert.equal((await prepareDevice(base)).outcome, CheckInOutcome.DeviceRevoked);
    assert.notEqual(await vault.load(USER), null);
  });
  it('treats an unknown future status as not approved', async () => {
    const { server, base } = setup();
    await prepareDevice(base);
    server.devices[0].status = 'suspended';
    assert.equal((await prepareDevice(base)).outcome, CheckInOutcome.AwaitingApproval);
  });
});

describe('prepareDevice: recovery and failures', () => {
  it('starts over when the server no longer knows the saved device (database rebuilt)', async () => {
    const { server, vault, base } = setup();
    await prepareDevice(base);
    const oldFingerprint = (await vault.load(USER)).fingerprint;
    server.devices.length = 0;
    const result = await prepareDevice(base);
    assert.equal(result.outcome, CheckInOutcome.AwaitingApproval);
    assert.equal(server.devices.length, 1);
    assert.notEqual((await vault.load(USER)).fingerprint, oldFingerprint);
  });
  it('starts over when the server holds a different key under the saved id', async () => {
    const { server, vault, base } = setup();
    await prepareDevice(base);
    server.devices[0].keyFingerprint = 'f'.repeat(64);
    await prepareDevice(base);
    assert.equal(server.devices.length, 2);
    assert.notEqual((await vault.load(USER)).fingerprint, 'f'.repeat(64));
  });
  it('recovers from a lost registration response without registering twice', async () => {
    const { server, vault, base } = setup();
    server.lostEnrollResponse = true;
    await assert.rejects(() => prepareDevice(base), (error) => error instanceof ApiError && error.isNetworkFailure);
    assert.equal((await vault.load(USER)).deviceId, null); // the key survived, unregistered locally
    const result = await prepareDevice(base);
    assert.equal(server.calls.enroll, 1);
    assert.equal(server.devices.length, 1);
    assert.equal(result.device.id, server.devices[0].id);
    assert.equal((await vault.load(USER)).deviceId, server.devices[0].id);
  });
  it('adopts the existing device when registration answers 409 because the key is already there', async () => {
    const { server, vault, base } = setup();
    const record = await vault.createKey(USER, 'x');
    server.devices.push({ id: randomUUID(), label: 'x', keyFingerprint: record.fingerprint, publicKey: record.publicKeyBase64, status: 'pending' });
    const hiddenFromFirstListing = server.endpoints.devices.mine;
    let listings = 0;
    server.endpoints.devices.mine = async () => { listings += 1; return listings === 1 ? [] : hiddenFromFirstListing(); };
    const result = await prepareDevice(base);
    assert.equal(result.device.id, server.devices[0].id);
    assert.equal(server.devices.length, 1);
  });
  it('rethrows a 409 when no device with this key can be found afterwards', async () => {
    const { server, base } = setup();
    server.failNext('enroll', new ApiError({ status: 409, detail: 'Conflict.' }));
    await assert.rejects(() => prepareDevice(base), (error) => error.status === 409);
  });
  it('rethrows other registration failures and leaves the unregistered key for the next try', async () => {
    const { server, vault, base } = setup();
    server.failNext('enroll', new ApiError({ status: 503 }));
    await assert.rejects(() => prepareDevice(base), (error) => error.status === 503);
    const kept = await vault.load(USER);
    assert.equal(kept.deviceId, null);
    assert.equal((await prepareDevice(base)).device.keyFingerprint, kept.fingerprint);
  });
  it('propagates a failure to list devices (for example a lost session) before touching the key', async () => {
    const { server, vault, base } = setup();
    server.failNext('mine', new ApiError({ status: 401 }));
    await assert.rejects(() => prepareDevice(base), (error) => error.isUnauthorized);
    assert.equal(await vault.load(USER), null);
  });
});

describe('checkInWithDevice: success and waiting states', () => {
  it('signs the server challenge and checks in; the server verifies the signature with a different crypto implementation', async () => {
    const { server, base } = setup();
    await prepareDevice(base);
    server.approveAll();
    const result = await checkInWithDevice({ ...base, qrToken: TOKEN });
    assert.equal(result.outcome, CheckInOutcome.CheckedIn);
    assert.equal(result.occupancy.roomCode, 'LH-1');
    assert.equal(result.error, null);
  });
  it('stops at "awaiting approval" without asking for a challenge', async () => {
    const { server, base } = setup();
    const result = await checkInWithDevice({ ...base, qrToken: TOKEN });
    assert.equal(result.outcome, CheckInOutcome.AwaitingApproval);
    assert.equal(server.calls.challenge, 0);
    assert.equal(server.calls.submit, 0);
  });
  it('stops at "revoked" without asking for a challenge', async () => {
    const { server, base } = setup();
    await prepareDevice(base);
    server.devices[0].status = 'revoked';
    const result = await checkInWithDevice({ ...base, qrToken: TOKEN });
    assert.equal(result.outcome, CheckInOutcome.DeviceRevoked);
    assert.equal(server.calls.challenge, 0);
  });
  it('registers, and after approval checks in on the next scan, with one device throughout', async () => {
    const { server, base } = setup();
    assert.equal((await checkInWithDevice({ ...base, qrToken: TOKEN })).outcome, CheckInOutcome.AwaitingApproval);
    server.approveAll();
    assert.equal((await checkInWithDevice({ ...base, qrToken: TOKEN })).outcome, CheckInOutcome.CheckedIn);
    assert.equal(server.devices.length, 1);
  });
  it('fetches a fresh challenge for every attempt (challenges are single use)', async () => {
    const { server, base } = setup();
    await prepareDevice(base);
    server.approveAll();
    await checkInWithDevice({ ...base, qrToken: TOKEN });
    await checkInWithDevice({ ...base, qrToken: TOKEN });
    assert.equal(server.calls.challenge, 2);
    assert.equal(server.calls.submit, 2);
  });
  it('sends the signature as base64 of exactly 64 bytes', async () => {
    const { server, base } = setup();
    await prepareDevice(base);
    server.approveAll();
    let sent;
    const original = server.endpoints.checkIn.submit;
    server.endpoints.checkIn.submit = async (body) => { sent = body; return original(body); };
    await checkInWithDevice({ ...base, qrToken: TOKEN });
    assert.equal(base64ToBytes(sent.signature).length, 64);
    assert.equal(sent.qrToken, TOKEN);
  });
});

describe('checkInWithDevice: refusals', () => {
  it('maps "room occupied" to an outcome', async () => {
    const { server, base } = setup();
    await prepareDevice(base);
    server.approveAll();
    server.failNext('submit', new ApiError({ status: 409, code: 'ROOM_OCCUPIED', title: 'The room is occupied.' }));
    const result = await checkInWithDevice({ ...base, qrToken: TOKEN });
    assert.equal(result.outcome, CheckInOutcome.RoomOccupied);
    assert.equal(result.error.isRoomOccupied, true);
  });
  it('maps an unknown or deactivated QR code (404 on check-in) to "room not found"', async () => {
    const { server, base } = setup();
    await prepareDevice(base);
    server.approveAll();
    server.failNext('submit', new ApiError({ status: 404, detail: 'Room not found.' }));
    assert.equal((await checkInWithDevice({ ...base, qrToken: TOKEN })).outcome, CheckInOutcome.RoomNotFound);
  });
  it('does not mistake a 404 on the challenge (device gone) for a missing room', async () => {
    const { server, base } = setup();
    await prepareDevice(base);
    server.approveAll();
    server.failNext('challenge', new ApiError({ status: 404, detail: 'Device not found.' }));
    const result = await checkInWithDevice({ ...base, qrToken: TOKEN });
    assert.equal(result.outcome, CheckInOutcome.Rejected);
    assert.equal(server.calls.submit, 0);
  });
  it('maps a 403 refusal (for instance a revoked-in-the-meantime device) to "rejected" with the server message', async () => {
    const { server, base } = setup();
    await prepareDevice(base);
    server.approveAll();
    server.failNext('submit', new ApiError({ status: 403, detail: 'Check-in is not allowed.' }));
    const result = await checkInWithDevice({ ...base, qrToken: TOKEN });
    assert.equal(result.outcome, CheckInOutcome.Rejected);
    assert.equal(result.error.message, 'Check-in is not allowed.');
  });
  it('a signature made for one room code is refused for another (the server checks the signed token)', async () => {
    const { server, base } = setup();
    await prepareDevice(base);
    server.approveAll();
    const original = server.endpoints.checkIn.submit;
    server.endpoints.checkIn.submit = async (body) => original({ ...body, qrToken: 'ZzZzZzZz98765432_-abc' });
    const result = await checkInWithDevice({ ...base, qrToken: TOKEN });
    assert.equal(result.outcome, CheckInOutcome.Rejected);
  });
});

describe('checkInWithDevice: failures and bad input', () => {
  it('lets a lost session (401) propagate so the page can send the person to sign in', async () => {
    const { server, base } = setup();
    await prepareDevice(base);
    server.approveAll();
    server.failNext('submit', new ApiError({ status: 401 }));
    await assert.rejects(() => checkInWithDevice({ ...base, qrToken: TOKEN }), (error) => error.isUnauthorized);
  });
  it('lets network failures and server faults propagate', async () => {
    const { server, base } = setup();
    await prepareDevice(base);
    server.approveAll();
    server.failNext('submit', new ApiError({ status: 0 }));
    await assert.rejects(() => checkInWithDevice({ ...base, qrToken: TOKEN }), (error) => error.isNetworkFailure);
    server.failNext('challenge', new ApiError({ status: 503 }));
    await assert.rejects(() => checkInWithDevice({ ...base, qrToken: TOKEN }), (error) => error.status === 503);
  });
  it('rejects an invalid QR token before any network call', async () => {
    const { server, base } = setup();
    for (const bad of ['', 'short', 'x'.repeat(65), 'has space 0123456789', null, undefined, 42]) {
      await assert.rejects(() => checkInWithDevice({ ...base, qrToken: bad }), TypeError, String(bad));
    }
    assert.equal(server.calls.mine, 0);
  });
  it('throws (does not sign) if the server sends a malformed nonce', async () => {
    const { server, base } = setup();
    await prepareDevice(base);
    server.approveAll();
    const original = server.endpoints.devices.challenge;
    server.endpoints.devices.challenge = async (id) => ({ ...(await original(id)), nonce: '***not base64***' });
    await assert.rejects(() => checkInWithDevice({ ...base, qrToken: TOKEN }));
    assert.equal(server.calls.submit, 0);
  });
  it('throws (does not sign) if the server sends a nonce shorter than the 16-byte minimum', async () => {
    const { server, base } = setup();
    await prepareDevice(base);
    server.approveAll();
    const original = server.endpoints.devices.challenge;
    server.endpoints.devices.challenge = async (id) => ({ ...(await original(id)), nonce: bytesToBase64(new Uint8Array(8)) });
    await assert.rejects(() => checkInWithDevice({ ...base, qrToken: TOKEN }), RangeError);
    assert.equal(server.calls.submit, 0);
  });
});
