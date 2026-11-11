import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import { base64ToBytes, bytesToBase64 } from '../../../src/FreeSpace.Web/wwwroot/js/core/base64.js';

describe('bytesToBase64', () => {
  it('encodes an empty array as an empty string', () => assert.equal(bytesToBase64(new Uint8Array()), ''));
  it('pads one, two and three byte inputs correctly', () => {
    assert.equal(bytesToBase64(Uint8Array.of(0x66)), 'Zg==');
    assert.equal(bytesToBase64(Uint8Array.of(0x66, 0x6f)), 'Zm8=');
    assert.equal(bytesToBase64(Uint8Array.of(0x66, 0x6f, 0x6f)), 'Zm9v');
  });
  it('accepts an ArrayBuffer as well as a Uint8Array', () => assert.equal(bytesToBase64(Uint8Array.of(1, 2, 3).buffer), 'AQID'));
  it('encodes all 256 byte values', () => {
    const everyByte = Uint8Array.from({ length: 256 }, (_, index) => index);
    assert.equal(bytesToBase64(everyByte), Buffer.from(everyByte).toString('base64'));
  });
  it('handles inputs larger than the internal chunk size', () => {
    const large = Uint8Array.from({ length: 100_000 }, (_, index) => index % 251);
    assert.equal(bytesToBase64(large), Buffer.from(large).toString('base64'));
  });
  it('rejects values that are not binary data', () => {
    assert.throws(() => bytesToBase64('text'), TypeError);
    assert.throws(() => bytesToBase64([1, 2, 3]), TypeError);
    assert.throws(() => bytesToBase64(null), TypeError);
  });
});

describe('base64ToBytes', () => {
  it('decodes padded and unpadded-length inputs', () => {
    assert.deepEqual([...base64ToBytes('Zg==')], [0x66]);
    assert.deepEqual([...base64ToBytes('Zm8=')], [0x66, 0x6f]);
    assert.deepEqual([...base64ToBytes('Zm9v')], [0x66, 0x6f, 0x6f]);
  });
  it('decodes the empty string to an empty array', () => assert.equal(base64ToBytes('').length, 0));
  it('round-trips random data of every length from 0 to 70', () => {
    for (let length = 0; length <= 70; length += 1) {
      const original = Uint8Array.from({ length }, (_, index) => (index * 37 + length) % 256);
      assert.deepEqual(base64ToBytes(bytesToBase64(original)), original);
    }
  });
  it('rejects missing padding', () => assert.throws(() => base64ToBytes('Zg'), TypeError));
  it('rejects URL-safe and foreign characters', () => {
    assert.throws(() => base64ToBytes('a-b_'), TypeError);
    assert.throws(() => base64ToBytes('Zm9v!'), TypeError);
  });
  it('rejects embedded whitespace and misplaced padding', () => {
    assert.throws(() => base64ToBytes('Zm9v\n'), TypeError);
    assert.throws(() => base64ToBytes('Z=9v'), TypeError);
    assert.throws(() => base64ToBytes('Zg==Zg=='), TypeError);
  });
  it('rejects non-strings', () => {
    assert.throws(() => base64ToBytes(null), TypeError);
    assert.throws(() => base64ToBytes(42), TypeError);
  });
});
