// The QR code on a door encodes {origin}/scan.html?t={token}. Tokens are 16-64 URL-safe characters (see Domain QRCode).

export const QR_TOKEN_PATTERN = /^[A-Za-z0-9_-]{16,64}$/;

/** @param {unknown} value @returns {boolean} */
export function isValidQrToken(value) {
  return typeof value === 'string' && QR_TOKEN_PATTERN.test(value);
}

/**
 * Reads the token from a query string such as "?t=abc...". Returns null when it is absent, repeated (ambiguous) or malformed,
 * so the page never sends garbage to the server.
 * @param {string} search location.search
 * @returns {string | null}
 */
export function extractQrToken(search) {
  if (typeof search !== 'string') return null;
  const values = new URLSearchParams(search).getAll('t');
  if (values.length !== 1) return null;
  return isValidQrToken(values[0]) ? values[0] : null;
}
