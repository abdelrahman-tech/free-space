// Client-side checks that mirror the server's domain rules so people get instant, field-level feedback.
// The server remains the authority: every rule here is re-checked there, and its field errors are shown too.

import { DAY_ORDER } from './format.js';

const ROOM_CODE = /^[A-Za-z0-9][A-Za-z0-9 ._-]*$/;
const USERNAME = /^[A-Za-z0-9._-]{3,64}$/;
const EMAIL = /^[^@\s]+@[^@\s]+\.[^@\s]+$/;
const WHOLE_NUMBER = /^[+-]?\d+$/;
const MAX_REPORT_DAYS = 366;
const REPORT_EARLIEST_DATE = '2000-01-01';
const REPORT_LATEST_DATE = '2100-12-31';

export const LIMITS = Object.freeze({
  roomCode: 32, building: 64, floorMin: -5, floorMax: 100, capacityMax: 5000, durationMin: 1, durationMax: 480,
  labType: 64, courseCode: 32, fullName: 150, email: 254, employeeId: 32, department: 100, office: 100,
  passwordMin: 8, passwordMax: 128, deviceLabel: 100,
});

const trimmed = (value) => (typeof value === 'string' ? value.trim() : '');
const hasControlCharacter = (value) => /\p{Cc}/u.test(value);

function requiredText(value, label, max) {
  const text = trimmed(value);
  if (!text) return `${label} is required.`;
  if (text.length > max) return `${label} must be at most ${max} characters.`;
  if (hasControlCharacter(text)) return `${label} contains invalid characters.`;
  return null;
}

function optionalText(value, label, max) {
  const text = trimmed(value);
  if (!text) return null;
  return requiredText(text, label, max);
}

function integerInRange(value, label, min, max) {
  const text = typeof value === 'string' ? value.trim() : value;
  if (text === '' || text === null || text === undefined) return `${label} is required.`;
  // Number() would also accept "1e1", "0x10" and "1.0"; only plain digits are a whole number a person typed.
  if (typeof text === 'string' && !WHOLE_NUMBER.test(text)) return `${label} must be a whole number.`;
  const number = typeof text === 'number' ? text : Number(text);
  if (!Number.isInteger(number)) return `${label} must be a whole number.`;
  if (number < min || number > max) return `${label} must be between ${min} and ${max}.`;
  return null;
}

/** @returns {string | null} an error message, or null when the password is acceptable */
export function validatePassword(password, label = 'Password') {
  if (typeof password !== 'string' || password.trim().length === 0) return `${label} is required.`;
  if (password.length < LIMITS.passwordMin) return `${label} must be at least ${LIMITS.passwordMin} characters.`;
  if (password.length > LIMITS.passwordMax) return `${label} must be at most ${LIMITS.passwordMax} characters.`;
  return null;
}

export function validateUsername(username) {
  const text = trimmed(username);
  if (!text) return 'Username is required.';
  if (!USERNAME.test(text)) return 'Username must be 3-64 characters: letters, digits, dot, underscore or hyphen.';
  return null;
}

export function validateEmail(email) {
  const text = trimmed(email);
  if (!text) return null; // optional
  if (text.length > LIMITS.email) return `Email must be at most ${LIMITS.email} characters.`;
  return EMAIL.test(text) ? null : 'Enter a valid email address.';
}

const compact = (errors) => Object.fromEntries(Object.entries(errors).filter(([, message]) => message));

/** @returns {Record<string, string>} field -> message, empty when valid */
export function validateRoomForm(values) {
  const code = trimmed(values.code);
  return compact({
    code: requiredText(values.code, 'Room code', LIMITS.roomCode)
      ?? (ROOM_CODE.test(code) ? null : 'Room code may use letters, digits, space, dot, underscore and hyphen, and must start with a letter or digit.'),
    building: requiredText(values.building, 'Building', LIMITS.building),
    floor: integerInRange(values.floor, 'Floor', LIMITS.floorMin, LIMITS.floorMax),
    capacity: integerInRange(values.capacity, 'Seats', 1, LIMITS.capacityMax),
    defaultDurationMinutes: integerInRange(values.defaultDurationMinutes, 'Default booking (minutes)', LIMITS.durationMin, LIMITS.durationMax),
    labType: values.roomType === 'lab' ? optionalText(values.labType, 'Lab type', LIMITS.labType) : null,
  });
}

const TIME = /^([01]\d|2[0-3]):[0-5]\d$/;
const DATE = /^\d{4}-\d{2}-\d{2}$/;

function isRealDate(text) {
  if (!DATE.test(text)) return false;
  const [year, month, day] = text.split('-').map(Number);
  const date = new Date(Date.UTC(year, month - 1, day));
  return date.getUTCFullYear() === year && date.getUTCMonth() === month - 1 && date.getUTCDate() === day;
}

export function validateScheduleForm(values) {
  const errors = {
    roomId: values.roomId ? null : 'Choose a room.',
    dayOfWeek: DAY_ORDER.includes(values.dayOfWeek) ? null : 'Choose a day.',
    startTime: TIME.test(values.startTime ?? '') ? null : 'Enter a start time as HH:MM.',
    endTime: TIME.test(values.endTime ?? '') ? null : 'Enter an end time as HH:MM.',
    courseCode: optionalText(values.courseCode, 'Course', LIMITS.courseCode),
    effectiveFrom: isRealDate(values.effectiveFrom ?? '') ? null : 'Enter a valid start date.',
    effectiveTo: isRealDate(values.effectiveTo ?? '') ? null : 'Enter a valid end date.',
  };
  if (!errors.startTime && !errors.endTime && values.endTime <= values.startTime) errors.endTime = 'End time must be after the start time.';
  if (!errors.effectiveFrom && !errors.effectiveTo && values.effectiveTo < values.effectiveFrom) errors.effectiveTo = 'End date cannot be before the start date.';
  return compact(errors);
}

/** @param {{from: string, to: string}} range ISO dates */
export function validateReportRange({ from, to }) {
  const errors = {
    from: isRealDate(from ?? '') ? null : 'Enter a valid start date.',
    to: isRealDate(to ?? '') ? null : 'Enter a valid end date.',
  };
  if (!errors.from && from < REPORT_EARLIEST_DATE) errors.from = `Dates must be between ${REPORT_EARLIEST_DATE} and ${REPORT_LATEST_DATE}.`;
  if (!errors.to && to > REPORT_LATEST_DATE) errors.to = `Dates must be between ${REPORT_EARLIEST_DATE} and ${REPORT_LATEST_DATE}.`;
  if (!errors.from && !errors.to) {
    const days = (Date.parse(`${to}T00:00:00Z`) - Date.parse(`${from}T00:00:00Z`)) / 86_400_000 + 1;
    if (days < 1) errors.to = 'End date cannot be before the start date.';
    else if (days > MAX_REPORT_DAYS) errors.to = `A report can cover at most ${MAX_REPORT_DAYS} days.`;
  }
  return compact(errors);
}

/** @param {{isCreate?: boolean}} options */
export function validateUserForm(values, { isCreate = true } = {}) {
  const errors = {
    fullName: requiredText(values.fullName, 'Full name', LIMITS.fullName),
    email: validateEmail(values.email),
  };
  if (isCreate) {
    errors.username = validateUsername(values.username);
    errors.password = validatePassword(values.password, 'First password');
    if (values.userType !== 'instructor' && values.userType !== 'admin') errors.userType = 'Choose a user type.';
    if (values.userType === 'instructor') {
      errors.employeeId = requiredText(values.employeeId, 'Employee ID', LIMITS.employeeId);
      errors.title = values.title === 'doctor' || values.title === 'teachingAssistant' ? null : 'Choose a title.';
      errors.department = optionalText(values.department, 'Department', LIMITS.department);
    }
    if (values.userType === 'admin') errors.office = optionalText(values.office, 'Office', LIMITS.office);
  }
  return compact(errors);
}
