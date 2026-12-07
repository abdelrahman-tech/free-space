// Display formatting. Everything here is pure: the current time is always passed in, never read, so it is testable.

const INVALID = '–'; // en dash shown instead of "Invalid Date"

/** @param {string | Date | null | undefined} value @returns {Date | null} */
function toDate(value) {
  if (value === null || value === undefined || value === '') return null;
  const date = value instanceof Date ? value : new Date(value);
  return Number.isNaN(date.getTime()) ? null : date;
}

/** 24-hour clock time such as "14:05", in the viewer's time zone unless one is given. */
export function formatClock(value, { timeZone } = {}) {
  const date = toDate(value);
  if (!date) return INVALID;
  return new Intl.DateTimeFormat('en-GB', { hour: '2-digit', minute: '2-digit', hourCycle: 'h23', timeZone }).format(date);
}

/** A calendar date ("2026-11-06") as "Fri 6 Nov 2026", without any time-zone shift. */
export function formatDate(isoDate) {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(isoDate ?? '');
  if (!match) return INVALID;
  const date = new Date(Date.UTC(Number(match[1]), Number(match[2]) - 1, Number(match[3])));
  if (date.getUTCMonth() !== Number(match[2]) - 1) return INVALID; // 2026-02-30 rolled over
  return new Intl.DateTimeFormat('en-GB', { weekday: 'short', day: 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC' }).format(date).replace(',', '');
}

/** An instant as "6 Nov 2026, 14:05". */
export function formatDateTime(value, { timeZone } = {}) {
  const date = toDate(value);
  if (!date) return INVALID;
  const day = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', year: 'numeric', timeZone }).format(date);
  return `${day}, ${formatClock(date, { timeZone })}`;
}

/** @param {number} totalMinutes @returns {string} "45 min", "1 h", "1 h 30 min" */
export function formatDuration(totalMinutes) {
  if (!Number.isFinite(totalMinutes) || totalMinutes < 0) return INVALID;
  const minutes = Math.round(totalMinutes);
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  if (hours === 0) return `${rest} min`;
  return rest === 0 ? `${hours} h` : `${hours} h ${rest} min`;
}

/** "+1 h 5 min", "\u221230 min" or "0 min": a difference between two durations, with a real minus sign. */
export function formatSignedDuration(minutes) {
  if (!Number.isFinite(minutes)) return INVALID;
  const rounded = Math.round(minutes);
  if (rounded === 0) return '0 min';
  return `${rounded > 0 ? '+' : '\u2212'}${formatDuration(Math.abs(rounded))}`;
}

/** Board wording for an occupied room: "ends in 23 min", "ends in 1 h 5 min", "ending now". */
export function formatEndsIn(untilValue, nowMs) {
  const until = toDate(untilValue);
  if (!until) return '';
  const remainingMs = until.getTime() - nowMs;
  if (remainingMs <= 0) return 'ending now';
  if (remainingMs < 60_000) return 'ends in under 1 min';
  return `ends in ${formatDuration(Math.ceil(remainingMs / 60_000))}`;
}

/** Live countdown "mm:ss", or "h:mm:ss" from one hour up. Negative input clamps to zero. */
export function formatCountdown(remainingMs) {
  if (!Number.isFinite(remainingMs)) return '--:--';
  const totalSeconds = Math.max(0, Math.ceil(remainingMs / 1000));
  const hours = Math.floor(totalSeconds / 3600);
  const minutes = Math.floor((totalSeconds % 3600) / 60);
  const seconds = totalSeconds % 60;
  const twoDigits = (value) => String(value).padStart(2, '0');
  return hours > 0 ? `${hours}:${twoDigits(minutes)}:${twoDigits(seconds)}` : `${twoDigits(minutes)}:${twoDigits(seconds)}`;
}

const TITLES = { doctor: 'Dr.', teachingAssistant: 'TA' };

/** @param {string | null | undefined} title API value "doctor" | "teachingAssistant" */
export function titleLabel(title) {
  return TITLES[title] ?? '';
}

export function occupantLabel(name, title) {
  const trimmed = (name ?? '').trim();
  if (!trimmed) return '';
  const prefix = titleLabel(title);
  return prefix ? `${prefix} ${trimmed}` : trimmed;
}

const ROOM_TYPES = { lectureHall: 'Lecture hall', lab: 'Lab' };
const STATUSES = { available: 'Available', occupied: 'Occupied' };
const DEVICE_STATUSES = { pending: 'Awaiting approval', approved: 'Approved', revoked: 'Revoked' };
const DAYS = { sunday: 'Sunday', monday: 'Monday', tuesday: 'Tuesday', wednesday: 'Wednesday', thursday: 'Thursday', friday: 'Friday', saturday: 'Saturday' };

export const roomTypeLabel = (value) => ROOM_TYPES[value] ?? String(value ?? '');
export const statusLabel = (value) => STATUSES[value] ?? String(value ?? '');
export const deviceStatusLabel = (value) => DEVICE_STATUSES[value] ?? String(value ?? '');
export const dayLabel = (value) => DAYS[value] ?? String(value ?? '');
export const DAY_ORDER = ['sunday', 'monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday'];

const PERMISSIONS = {
  VIEW_ROOMS: 'See live room availability',
  CHECK_IN: 'Check in to rooms',
  MANAGE_ROOMS: 'Manage rooms and timetable',
  MANAGE_DEVICES: 'Approve and revoke phones',
  MANAGE_USERS: 'Manage user accounts',
  VIEW_REPORTS: 'View usage reports',
};
const USER_TYPES = { instructor: 'Instructor', admin: 'Administrator' };

export const permissionLabel = (code) => PERMISSIONS[code] ?? String(code ?? '');
export const userTypeLabel = (value) => USER_TYPES[value] ?? String(value ?? '');

/** @param {number} floor */
export function floorLabel(floor) {
  if (!Number.isInteger(floor)) return INVALID;
  if (floor === 0) return 'Ground floor';
  return floor < 0 ? `Basement ${-floor}` : `Floor ${floor}`;
}

/** @param {number} rate utilisation as a fraction (0.5 -> "50%"); values above 1 are shown honestly, not clamped */
export function percent(rate) {
  return Number.isFinite(rate) ? `${Math.round(rate * 100)}%` : INVALID;
}

/** First 12 hex digits of a key fingerprint in groups of four ("967f 944d 486a"), so a narrow screen wraps between groups, never inside one. */
export function shortFingerprint(fingerprint) {
  if (typeof fingerprint !== 'string') return '';
  const digits = fingerprint.trim().toLowerCase().replace(/[^0-9a-f]/g, '').slice(0, 12);
  return digits.replace(/(.{4})(?=.)/g, '$1 ');
}
