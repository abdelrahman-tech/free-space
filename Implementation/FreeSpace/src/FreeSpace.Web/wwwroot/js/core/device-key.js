// The phone's proof of identity: an ECDSA P-256 key pair created in the browser. The private key is generated as
// non-extractable, so scripts (including this one) can ask the browser to sign with it but can never read it out.
// Only the public key (SPKI, base64) ever leaves the phone; the server verifies each check-in against it.

import { bytesToBase64 } from './base64.js';
import { buildScanMessage, isUsableGuid } from './scan-message.js';

export const KEY_ALGORITHM = Object.freeze({ name: 'ECDSA', namedCurve: 'P-256' });
export const SIGNATURE_ALGORITHM = Object.freeze({ name: 'ECDSA', hash: 'SHA-256' });
export const SIGNATURE_LENGTH = 64; // IEEE P1363: r || s, 32 bytes each
export const MAX_LABEL_LENGTH = 100;
export const VAULT_RECORD_VERSION = 1;

const FINGERPRINT = /^[0-9a-f]{64}$/;

const defaultSubtle = () => {
  const subtle = globalThis.crypto?.subtle;
  if (!subtle) throw new Error('This browser cannot create device keys. Use a current browser over HTTPS.');
  return subtle;
};

const toHex = (bytes) => Array.from(bytes, (byte) => byte.toString(16).padStart(2, '0')).join('');

/** Lower-case hex SHA-256 of the DER-encoded public key: the identifier the server calls keyFingerprint. */
export async function computeFingerprint(publicKeySpki, { subtle = defaultSubtle() } = {}) {
  if (!(publicKeySpki instanceof Uint8Array) || publicKeySpki.length === 0) throw new TypeError('publicKeySpki must be a non-empty Uint8Array.');
  return toHex(new Uint8Array(await subtle.digest('SHA-256', publicKeySpki)));
}

/** @returns {Promise<{privateKey: CryptoKey, publicKeySpki: Uint8Array, publicKeyBase64: string, fingerprint: string}>} */
export async function generateDeviceKey({ subtle = defaultSubtle() } = {}) {
  const pair = await subtle.generateKey(KEY_ALGORITHM, false, ['sign', 'verify']);
  const publicKeySpki = new Uint8Array(await subtle.exportKey('spki', pair.publicKey));
  return {
    privateKey: pair.privateKey,
    publicKeySpki,
    publicKeyBase64: bytesToBase64(publicKeySpki),
    fingerprint: await computeFingerprint(publicKeySpki, { subtle }),
  };
}

/**
 * Signs the exact bytes the server rebuilds (see scan-message.js), so a signature is bound to one challenge, one room token and one device.
 * @returns {Promise<Uint8Array>} the 64-byte signature
 */
export async function signScanMessage({ privateKey, nonce, qrToken, deviceId }, { subtle = defaultSubtle() } = {}) {
  if (!privateKey || privateKey.type !== 'private') throw new TypeError('privateKey must be a private CryptoKey.');
  const message = buildScanMessage(nonce, qrToken, deviceId);
  const signature = new Uint8Array(await subtle.sign(SIGNATURE_ALGORITHM, privateKey, message));
  if (signature.length !== SIGNATURE_LENGTH) throw new Error(`Unexpected signature length ${signature.length}; expected ${SIGNATURE_LENGTH}.`);
  return signature;
}

const BROWSERS = [
  [/\bEdgA?\/|\bEdgiOS\//, 'Edge'],
  [/\bOPR\/|\bOpera\b/, 'Opera'],
  [/\bSamsungBrowser\//, 'Samsung Internet'],
  [/\bFirefox\/|\bFxiOS\//, 'Firefox'],
  [/\bChrome\/|\bCriOS\//, 'Chrome'],
  [/\bSafari\//, 'Safari'],
];
const SYSTEMS = [
  [/\bAndroid\b/, 'Android'],
  [/\biPhone\b/, 'iPhone'],
  [/\biPad\b/, 'iPad'],
  [/\bCrOS\b/, 'ChromeOS'],
  [/\bWindows\b/, 'Windows'],
  [/\bMac OS X\b|\bMacintosh\b/, 'Mac'],
  [/\bLinux\b|\bX11\b/, 'Linux'],
];

/** A short, human-readable default label for the "my phones" list, e.g. "Chrome on Android". */
export function describeThisDevice(userAgent) {
  if (typeof userAgent !== 'string' || userAgent.trim() === '') return 'Unknown device';
  const browser = BROWSERS.find(([pattern]) => pattern.test(userAgent))?.[1];
  const system = SYSTEMS.find(([pattern]) => pattern.test(userAgent))?.[1];
  const label = browser && system ? `${browser} on ${system}` : browser ?? system ?? 'Unknown device';
  return label.slice(0, MAX_LABEL_LENGTH);
}

// ---- storage ---------------------------------------------------------------------------------------------------

/** In-memory store with the same shape as the IndexedDB one: used by tests, and as a fallback when IndexedDB is unavailable. */
export function createMemoryStore() {
  const entries = new Map();
  return {
    persistent: false,
    async get(key) { return entries.get(key); },
    async set(key, value) { entries.set(key, structuredClone(value)); },
    async delete(key) { entries.delete(key); },
  };
}

/** IndexedDB can store CryptoKey objects directly, which is the only way a non-extractable key survives a page reload. */
export function createIndexedDbStore({ indexedDB = globalThis.indexedDB, databaseName = 'free-space', storeName = 'device-keys' } = {}) {
  if (!indexedDB) throw new Error('IndexedDB is not available in this browser.');
  let opening = null;

  const open = () => {
    opening ??= new Promise((resolve, reject) => {
      const request = indexedDB.open(databaseName, 1);
      request.onupgradeneeded = () => { request.result.createObjectStore(storeName); };
      request.onsuccess = () => {
        const database = request.result;
        database.onversionchange = () => { database.close(); opening = null; };
        resolve(database);
      };
      request.onerror = () => { opening = null; reject(request.error ?? new Error('The device key store could not be opened.')); };
      request.onblocked = () => { opening = null; reject(new Error('The device key store is blocked by another tab. Close other Free Space tabs and retry.')); };
    });
    return opening;
  };

  const run = async (mode, action) => {
    const database = await open();
    return new Promise((resolve, reject) => {
      const transaction = database.transaction(storeName, mode);
      let result;
      const request = action(transaction.objectStore(storeName));
      request.onsuccess = () => { result = request.result; };
      transaction.oncomplete = () => resolve(result);
      transaction.onerror = () => reject(transaction.error ?? new Error('The device key store failed.'));
      transaction.onabort = () => reject(transaction.error ?? new Error('The device key store operation was cancelled.'));
    });
  };

  return {
    persistent: true,
    get: (key) => run('readonly', (store) => store.get(key)),
    set: (key, value) => run('readwrite', (store) => store.put(value, key)),
    delete: (key) => run('readwrite', (store) => store.delete(key)),
  };
}

/** One record per signed-in user, because several instructors may share a browser profile. */
export function isValidRecord(record, userId) {
  return record !== null && typeof record === 'object'
    && record.version === VAULT_RECORD_VERSION
    && record.userId === userId
    && (record.deviceId === null || isUsableGuid(record.deviceId))
    && record.privateKey !== null && typeof record.privateKey === 'object' && record.privateKey.type === 'private'
    && record.privateKey.algorithm?.name === 'ECDSA'
    && typeof record.publicKeyBase64 === 'string' && record.publicKeyBase64.length > 0
    && typeof record.fingerprint === 'string' && FINGERPRINT.test(record.fingerprint);
}

export class DeviceVault {
  /** @param {{get(key: string): Promise<unknown>, set(key: string, value: unknown): Promise<void>, delete(key: string): Promise<void>}} store */
  constructor(store) {
    if (!store || typeof store.get !== 'function' || typeof store.set !== 'function' || typeof store.delete !== 'function') {
      throw new TypeError('A store with get, set and delete is required.');
    }
    this.store = store;
  }

  /** False when keys only live in memory (IndexedDB unavailable, e.g. some private-browsing modes): the key is lost on reload. */
  get persistent() {
    return this.store.persistent !== false;
  }

  static keyFor(userId) {
    if (typeof userId !== 'string' || !isUsableGuid(userId)) throw new TypeError('userId must be a GUID.');
    return `device:${userId.toLowerCase()}`;
  }

  /** @returns {Promise<object | null>} the saved record, or null when there is none or it is damaged (damaged records are removed) */
  async load(userId) {
    const key = DeviceVault.keyFor(userId);
    const record = await this.store.get(key);
    if (record === undefined || record === null) return null;
    if (!isValidRecord(record, userId.toLowerCase())) {
      await this.store.delete(key);
      return null;
    }
    return record;
  }

  /** Creates and stores a fresh key pair that is not yet registered with the server (deviceId = null). */
  async createKey(userId, label, { subtle = defaultSubtle(), now = () => new Date() } = {}) {
    const generated = await generateDeviceKey({ subtle });
    const record = {
      version: VAULT_RECORD_VERSION,
      userId: userId.toLowerCase(),
      deviceId: null,
      privateKey: generated.privateKey,
      publicKeyBase64: generated.publicKeyBase64,
      fingerprint: generated.fingerprint,
      label: String(label ?? '').trim().slice(0, MAX_LABEL_LENGTH),
      createdAt: now().toISOString(),
    };
    await this.store.set(DeviceVault.keyFor(userId), record);
    return record;
  }

  /** Remembers the server-assigned id once enrolment succeeded. */
  async attachDeviceId(userId, deviceId) {
    if (!isUsableGuid(deviceId)) throw new TypeError('deviceId must be a non-nil GUID.');
    const record = await this.load(userId);
    if (record === null) throw new Error('There is no local device key to attach the id to.');
    const updated = { ...record, deviceId: deviceId.toLowerCase() };
    await this.store.set(DeviceVault.keyFor(userId), updated);
    return updated;
  }

  async remove(userId) {
    await this.store.delete(DeviceVault.keyFor(userId));
  }
}

/**
 * Opens the IndexedDB-backed vault; if IndexedDB is missing or refuses to open, falls back to an in-memory vault
 * so check-in still works for this visit (the page tells the person the phone will need approval again next time).
 */
export async function openDeviceVault({ indexedDB = globalThis.indexedDB } = {}) {
  try {
    const store = createIndexedDbStore({ indexedDB });
    await store.get('probe');
    return new DeviceVault(store);
  } catch {
    return new DeviceVault(createMemoryStore());
  }
}
