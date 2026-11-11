import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import {
  buildScanMessage, guidToBytes, isUsableGuid, NONCE_MAX_LENGTH, NONCE_MIN_LENGTH, TOKEN_MAX_LENGTH,
} from '../../../src/FreeSpace.Web/wwwroot/js/core/scan-message.js';

const hex = (bytes) => Buffer.from(bytes).toString('hex');
const DEVICE = '3f2504e0-4f89-11d3-9a0c-0305e82c3301';
const nonce = (length = 32, fill = 0xa5) => new Uint8Array(length).fill(fill);

describe('isUsableGuid', () => {
  it('accepts lower and upper case canonical GUIDs', () => {
    assert.equal(isUsableGuid(DEVICE), true);
    assert.equal(isUsableGuid(DEVICE.toUpperCase()), true);
  });
  it('rejects the nil GUID', () => assert.equal(isUsableGuid('00000000-0000-0000-0000-000000000000'), false));
  it('rejects braces, missing hyphens and wrong lengths', () => {
    assert.equal(isUsableGuid(`{${DEVICE}}`), false);
    assert.equal(isUsableGuid(DEVICE.replaceAll('-', '')), false);
    assert.equal(isUsableGuid(DEVICE.slice(0, -1)), false);
    assert.equal(isUsableGuid(`${DEVICE}0`), false);
  });
  it('rejects non-hex digits and trailing newline', () => {
    assert.equal(isUsableGuid(DEVICE.replace('3f', 'zz')), false);
    assert.equal(isUsableGuid(`${DEVICE}\n`), false);
  });
  it('rejects non-strings', () => {
    for (const bad of [null, undefined, 7, {}]) assert.equal(isUsableGuid(bad), false);
  });
});

describe('guidToBytes', () => {
  it('writes the digits in the order they are printed (RFC 4122 big-endian)', () => {
    assert.equal(hex(guidToBytes(DEVICE)), '3f2504e04f8911d39a0c0305e82c3301');
  });
  it('is case-insensitive', () => assert.equal(hex(guidToBytes(DEVICE.toUpperCase())), hex(guidToBytes(DEVICE))));
  it('always yields 16 bytes', () => assert.equal(guidToBytes('ffffffff-ffff-ffff-ffff-ffffffffffff').length, 16));
  it('throws a TypeError for a malformed GUID', () => assert.throws(() => guidToBytes('nope'), TypeError));
  it('throws a TypeError for the nil GUID', () => assert.throws(() => guidToBytes('00000000-0000-0000-0000-000000000000'), TypeError));
});

describe('buildScanMessage', () => {
  it('matches the byte-exact vector that the C# ScanMessage test pins', () => {
    const message = buildScanMessage(Uint8Array.from({ length: 32 }, (_, index) => index), 'AbCdEfGh01234567_-xyz', DEVICE);
    assert.equal(hex(message),
      '465331' + '0020' + '000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f' +
      '0015' + Buffer.from('AbCdEfGh01234567_-xyz').toString('hex') + '3f2504e04f8911d39a0c0305e82c3301');
  });
  it('starts with the FS1 marker and lays out the fields at the documented offsets', () => {
    const message = buildScanMessage(nonce(20), 'a'.repeat(16), DEVICE);
    assert.equal(Buffer.from(message.subarray(0, 3)).toString('ascii'), 'FS1');
    assert.equal(new DataView(message.buffer).getUint16(3, false), 20);
    assert.equal(new DataView(message.buffer).getUint16(3 + 2 + 20, false), 16);
    assert.equal(message.length, 3 + 2 + 20 + 2 + 16 + 16);
  });
  it('accepts exactly the minimum and maximum nonce length', () => {
    assert.equal(buildScanMessage(nonce(NONCE_MIN_LENGTH), 'a'.repeat(16), DEVICE).length, 3 + 2 + 16 + 2 + 16 + 16);
    assert.equal(buildScanMessage(nonce(NONCE_MAX_LENGTH), 'a'.repeat(16), DEVICE).length, 3 + 2 + 64 + 2 + 16 + 16);
  });
  it('rejects a nonce one byte too short or too long', () => {
    assert.throws(() => buildScanMessage(nonce(NONCE_MIN_LENGTH - 1), 'a'.repeat(16), DEVICE), RangeError);
    assert.throws(() => buildScanMessage(nonce(NONCE_MAX_LENGTH + 1), 'a'.repeat(16), DEVICE), RangeError);
  });
  it('rejects a nonce that is not a Uint8Array', () => {
    assert.throws(() => buildScanMessage([...nonce()], 'a'.repeat(16), DEVICE), TypeError);
    assert.throws(() => buildScanMessage(null, 'a'.repeat(16), DEVICE), TypeError);
  });
  it('counts UTF-8 bytes, not characters, in the token length prefix', () => {
    const message = buildScanMessage(nonce(), 'é'.repeat(10), DEVICE);        // 10 characters, 20 bytes
    assert.equal(new DataView(message.buffer).getUint16(3 + 2 + 32, false), 20);
  });
  it('rejects an empty, blank, over-long or control-character token', () => {
    assert.throws(() => buildScanMessage(nonce(), '', DEVICE), RangeError);
    assert.throws(() => buildScanMessage(nonce(), '   ', DEVICE), RangeError);
    assert.throws(() => buildScanMessage(nonce(), 'a'.repeat(TOKEN_MAX_LENGTH + 1), DEVICE), RangeError);
    assert.throws(() => buildScanMessage(nonce(), 'abc\u0000defghijklmnop', DEVICE), RangeError);
  });
  it('trims the token exactly as the server does before encoding it', () => {
    assert.deepEqual(buildScanMessage(nonce(), '  AbCdEfGh01234567  ', DEVICE), buildScanMessage(nonce(), 'AbCdEfGh01234567', DEVICE));
  });
  it('rejects a non-string token and a bad device id', () => {
    assert.throws(() => buildScanMessage(nonce(), 12345, DEVICE), TypeError);
    assert.throws(() => buildScanMessage(nonce(), 'a'.repeat(16), 'not-a-guid'), TypeError);
  });
  it('produces different messages when any input differs', () => {
    const base = hex(buildScanMessage(nonce(), 'a'.repeat(16), DEVICE));
    assert.notEqual(base, hex(buildScanMessage(nonce(32, 0x5a), 'a'.repeat(16), DEVICE)));
    assert.notEqual(base, hex(buildScanMessage(nonce(), 'b'.repeat(16), DEVICE)));
    assert.notEqual(base, hex(buildScanMessage(nonce(), 'a'.repeat(16), DEVICE.replace('3f', '3e'))));
  });
});
