// Standard base64 (RFC 4648 section 4, padded): the encoding System.Text.Json uses for byte[] in the API.

const STRICT_BASE64 = /^(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?$/;
const CHUNK_SIZE = 0x8000; // keeps String.fromCharCode(...args) below the engine's argument limit

/** @param {Uint8Array | ArrayBuffer} bytes @returns {string} */
export function bytesToBase64(bytes) {
  const view = bytes instanceof ArrayBuffer ? new Uint8Array(bytes) : bytes;
  if (!(view instanceof Uint8Array)) throw new TypeError('bytesToBase64 expects a Uint8Array or an ArrayBuffer.');
  let binary = '';
  for (let offset = 0; offset < view.length; offset += CHUNK_SIZE) {
    binary += String.fromCharCode(...view.subarray(offset, offset + CHUNK_SIZE));
  }
  return btoa(binary);
}

/** Strict: rejects whitespace, URL-safe characters and missing or misplaced padding. @param {string} text @returns {Uint8Array} */
export function base64ToBytes(text) {
  if (typeof text !== 'string' || !STRICT_BASE64.test(text)) throw new TypeError('The value is not valid base64.');
  const binary = atob(text);
  const bytes = new Uint8Array(binary.length);
  for (let index = 0; index < binary.length; index += 1) bytes[index] = binary.charCodeAt(index);
  return bytes;
}
