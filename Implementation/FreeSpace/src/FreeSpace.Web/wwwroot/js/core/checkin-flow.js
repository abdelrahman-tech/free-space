// The phone-side check-in sequence, separated from the page so it can be tested without a browser:
//   local key (create once) -> register with the server -> wait for approval -> challenge -> sign -> check in.
// Each step is safe to repeat: a reload, a lost response or a retry never creates a second device or a stale half-state.

import { ApiError } from './api.js';
import { base64ToBytes, bytesToBase64 } from './base64.js';
import { signScanMessage } from './device-key.js';
import { isValidQrToken } from './qr-token.js';

export const CheckInOutcome = Object.freeze({
  Ready: 'ready',
  CheckedIn: 'checked-in',
  AwaitingApproval: 'awaiting-approval',
  DeviceRevoked: 'device-revoked',
  RoomOccupied: 'room-occupied',
  RoomNotFound: 'room-not-found',
  Rejected: 'rejected',
});

const asOutcome = (status) => {
  if (status === 'approved') return CheckInOutcome.Ready;
  if (status === 'revoked') return CheckInOutcome.DeviceRevoked;
  return CheckInOutcome.AwaitingApproval; // "pending", and anything a newer server might add: never sign for an unknown state
};

/**
 * Makes sure this browser has a key the server knows about, and reports where that device stands.
 * @returns {Promise<{outcome: string, device: object, record: object}>}
 */
export async function prepareDevice({ vault, endpoints, userId, label, subtle }) {
  let record = await vault.load(userId);
  let registered = await endpoints.devices.mine();

  // A saved id the server does not recognise (database rebuilt, other environment) or one whose key differs can never work again.
  if (record !== null && record.deviceId !== null) {
    const known = registered.find((device) => device.id.toLowerCase() === record.deviceId);
    if (known === undefined || known.keyFingerprint !== record.fingerprint) {
      await vault.remove(userId);
      record = null;
    }
  }
  if (record === null) record = await vault.createKey(userId, label, { subtle });

  let device = null;
  if (record.deviceId !== null) {
    device = registered.find((candidate) => candidate.id.toLowerCase() === record.deviceId);
  } else {
    // Recovery: an earlier attempt may have registered this key and then lost the response.
    device = registered.find((candidate) => candidate.keyFingerprint === record.fingerprint) ?? null;
    if (device === null) {
      try {
        device = await endpoints.devices.enroll({ publicKey: record.publicKeyBase64, label: record.label });
      } catch (error) {
        if (!(error instanceof ApiError) || error.status !== 409) throw error;
        registered = await endpoints.devices.mine();
        device = registered.find((candidate) => candidate.keyFingerprint === record.fingerprint) ?? null;
        if (device === null) throw error;
      }
    }
    record = await vault.attachDeviceId(userId, device.id);
  }
  return { outcome: asOutcome(device.status), device, record };
}

/**
 * Runs the whole sequence for one scanned QR code.
 * Expected refusals come back as outcomes; sign-in loss, network failures and server faults are thrown for the page to show.
 * @returns {Promise<{outcome: string, device: object | null, occupancy: object | null, error: ApiError | null}>}
 */
export async function checkInWithDevice({ vault, endpoints, userId, qrToken, label, subtle }) {
  if (!isValidQrToken(qrToken)) throw new TypeError('The QR code is not a valid Free Space room code.');

  const prepared = await prepareDevice({ vault, endpoints, userId, label, subtle });
  if (prepared.outcome !== CheckInOutcome.Ready) return { outcome: prepared.outcome, device: prepared.device, occupancy: null, error: null };

  const { device, record } = prepared;
  const rejected = (error) => ({ outcome: CheckInOutcome.Rejected, device, occupancy: null, error });
  const isRefusal = (error) => error instanceof ApiError && [400, 403, 404, 409].includes(error.status);

  let challenge;
  try {
    challenge = await endpoints.devices.challenge(device.id);
  } catch (error) {
    if (isRefusal(error)) return rejected(error); // e.g. the device was revoked a moment ago; a 404 here means the device, not the room
    throw error;
  }

  const signature = await signScanMessage({ privateKey: record.privateKey, nonce: base64ToBytes(challenge.nonce), qrToken, deviceId: device.id }, { subtle });
  try {
    const occupancy = await endpoints.checkIn.submit({
      qrToken, deviceId: device.id, challengeId: challenge.challengeId, signature: bytesToBase64(signature),
    });
    return { outcome: CheckInOutcome.CheckedIn, device, occupancy, error: null };
  } catch (error) {
    if (!(error instanceof ApiError)) throw error;
    if (error.isRoomOccupied) return { outcome: CheckInOutcome.RoomOccupied, device, occupancy: null, error };
    if (error.isNotFound) return { outcome: CheckInOutcome.RoomNotFound, device, occupancy: null, error };
    if (isRefusal(error)) return rejected(error);
    throw error;
  }
}
