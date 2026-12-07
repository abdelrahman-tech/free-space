// Builds the exact byte string a device signs for a scan. It MUST stay identical to
// FreeSpace.Domain.Devices.ScanMessage.Build on the server:
//   "FS1" || u16be(len(nonce)) || nonce || u16be(len(token)) || token(UTF-8) || deviceId (16 bytes, RFC 4122 big-endian)
// The length prefixes make the encoding unambiguous, so a signature cannot be replayed against a different (nonce, token) split.

export const NONCE_MIN_LENGTH = 16;
export const NONCE_MAX_LENGTH = 64;
export const TOKEN_MAX_LENGTH = 128;

const FORMAT_MARKER = new TextEncoder().encode('FS1');
const GUID_PATTERN = /^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/;
const CONTROL_CHARACTER = /\p{Cc}/u;

/** @param {string} text @returns {boolean} true for a canonical 8-4-4-4-12 GUID that is not all zeros */
export function isUsableGuid(text) {
  return typeof text === 'string' && GUID_PATTERN.test(text) && !/^[0-]+$/.test(text);
}

/** @param {string} guid @returns {Uint8Array} the 16 bytes in the order the digits are written (RFC 4122 big-endian) */
export function guidToBytes(guid) {
  if (!isUsableGuid(guid)) throw new TypeError('The device id must be a non-empty GUID such as 3f2504e0-4f89-11d3-9a0c-0305e82c3301.');
  const hex = guid.replaceAll('-', '');
  const bytes = new Uint8Array(16);
  for (let index = 0; index < 16; index += 1) bytes[index] = Number.parseInt(hex.slice(index * 2, index * 2 + 2), 16);
  return bytes;
}

/**
 * @param {Uint8Array} nonce the server's challenge (16-64 bytes)
 * @param {string} qrToken the token from the scanned QR code
 * @param {string} deviceId this device's GUID
 * @returns {Uint8Array}
 */
export function buildScanMessage(nonce, qrToken, deviceId) {
  if (!(nonce instanceof Uint8Array)) throw new TypeError('The nonce must be a Uint8Array.');
  if (nonce.length < NONCE_MIN_LENGTH || nonce.length > NONCE_MAX_LENGTH) {
    throw new RangeError(`The nonce must be ${NONCE_MIN_LENGTH}-${NONCE_MAX_LENGTH} bytes.`);
  }
  if (typeof qrToken !== 'string') throw new TypeError('The QR token must be a string.');
  const token = qrToken.trim();
  if (token.length === 0 || token.length > TOKEN_MAX_LENGTH || CONTROL_CHARACTER.test(token)) {
    throw new RangeError(`The QR token must be 1-${TOKEN_MAX_LENGTH} visible characters.`);
  }
  const tokenBytes = new TextEncoder().encode(token);
  const deviceBytes = guidToBytes(deviceId);

  const message = new Uint8Array(FORMAT_MARKER.length + 2 + nonce.length + 2 + tokenBytes.length + 16);
  const view = new DataView(message.buffer);
  let cursor = 0;
  message.set(FORMAT_MARKER, cursor); cursor += FORMAT_MARKER.length;
  view.setUint16(cursor, nonce.length, false); cursor += 2;
  message.set(nonce, cursor); cursor += nonce.length;
  view.setUint16(cursor, tokenBytes.length, false); cursor += 2;
  message.set(tokenBytes, cursor); cursor += tokenBytes.length;
  message.set(deviceBytes, cursor);
  return message;
}
