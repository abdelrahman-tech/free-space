import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import { extractQrToken, isValidQrToken } from '../../../src/FreeSpace.Web/wwwroot/js/core/qr-token.js';

const GOOD = 'AbCdEfGh01234567_-xyz';

describe('isValidQrToken', () => {
  it('accepts the shortest and longest allowed tokens', () => {
    assert.equal(isValidQrToken('a'.repeat(16)), true);
    assert.equal(isValidQrToken('a'.repeat(64)), true);
  });
  it('rejects one character too short or too long', () => {
    assert.equal(isValidQrToken('a'.repeat(15)), false);
    assert.equal(isValidQrToken('a'.repeat(65)), false);
  });
  it('accepts URL-safe punctuation', () => assert.equal(isValidQrToken(GOOD), true));
  it('rejects characters outside the URL-safe alphabet', () => {
    for (const bad of ['a'.repeat(15) + '+', 'a'.repeat(15) + '/', 'a'.repeat(15) + ' ', 'a'.repeat(15) + '=', 'a'.repeat(15) + 'é']) {
      assert.equal(isValidQrToken(bad), false, bad);
    }
  });
  it('rejects a trailing newline, which a loose $ anchor would let through', () => assert.equal(isValidQrToken(`${GOOD}\n`), false));
  it('rejects non-strings', () => {
    for (const bad of [null, undefined, 42, {}, []]) assert.equal(isValidQrToken(bad), false);
  });
});

describe('extractQrToken', () => {
  it('reads the token from a query string', () => assert.equal(extractQrToken(`?t=${GOOD}`), GOOD));
  it('ignores unrelated parameters', () => assert.equal(extractQrToken(`?a=1&t=${GOOD}&b=2`), GOOD));
  it('returns null when the parameter is missing or the query is empty', () => {
    assert.equal(extractQrToken(''), null);
    assert.equal(extractQrToken('?x=1'), null);
  });
  it('returns null when the parameter is repeated, because the intent is ambiguous', () => assert.equal(extractQrToken(`?t=${GOOD}&t=${GOOD}`), null));
  it('returns null for a malformed token instead of passing it on', () => {
    assert.equal(extractQrToken('?t=short'), null);
    assert.equal(extractQrToken(`?t=${'a'.repeat(65)}`), null);
    assert.equal(extractQrToken('?t='), null);
  });
  it('decodes percent-escapes before validating', () => {
    assert.equal(extractQrToken(`?t=${encodeURIComponent(`${GOOD}+`)}`), null);
    assert.equal(extractQrToken('?t=AbCdEfGh01234567%5Fxyz'), 'AbCdEfGh01234567_xyz');
  });
  it('returns null for non-string input', () => {
    assert.equal(extractQrToken(undefined), null);
    assert.equal(extractQrToken(null), null);
  });
});
