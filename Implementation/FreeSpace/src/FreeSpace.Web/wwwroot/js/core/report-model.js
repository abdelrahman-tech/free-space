// Pure helpers for the reports page: per-room totals, date defaults and ordering.

import { naturalCompare } from './room-model.js';

const pad = (number) => String(number).padStart(2, '0');

/** Local calendar date as yyyy-mm-dd. Uses the local parts on purpose: toISOString() would give the UTC date, which is "tomorrow" late in the evening east of Greenwich. */
export const isoDateLocal = (date = new Date()) => `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;

/** Adds whole days to an ISO date using UTC arithmetic, so daylight-saving changes cannot shift the result. */
export function shiftIsoDate(isoDate, days) {
  const [year, month, day] = isoDate.split('-').map(Number);
  const shifted = new Date(Date.UTC(year, month - 1, day + days));
  return `${shifted.getUTCFullYear()}-${pad(shifted.getUTCMonth() + 1)}-${pad(shifted.getUTCDate())}`;
}

/** The last `days` days ending today (inclusive), as the default report period. */
export function defaultReportRange(today = isoDateLocal(), days = 30) {
  return { from: shiftIsoDate(today, -(days - 1)), to: today };
}

export function totalsOf(entries) {
  let scheduledMinutes = 0;
  let actualMinutes = 0;
  for (const entry of entries) {
    scheduledMinutes += entry.scheduledMinutes;
    actualMinutes += entry.actualMinutes;
  }
  return { scheduledMinutes, actualMinutes, varianceMinutes: actualMinutes - scheduledMinutes };
}

/** Actual divided by scheduled, or null when nothing was scheduled (a ratio of zero would read as "unused"). */
export const utilizationOf = (scheduledMinutes, actualMinutes) => (scheduledMinutes > 0 ? actualMinutes / scheduledMinutes : null);

/** @param {Map<string, string>} roomCodeById @returns {object[]} one row per room, ordered by room code */
export function aggregateByRoom(entries, roomCodeById = new Map()) {
  const rows = new Map();
  for (const entry of entries) {
    const row = rows.get(entry.roomId) ?? { roomId: entry.roomId, roomCode: roomCodeById.get(entry.roomId) ?? 'Removed room', scheduledMinutes: 0, actualMinutes: 0, days: 0 };
    row.scheduledMinutes += entry.scheduledMinutes;
    row.actualMinutes += entry.actualMinutes;
    row.days += 1;
    rows.set(entry.roomId, row);
  }
  return [...rows.values()]
    .map((row) => ({ ...row, varianceMinutes: row.actualMinutes - row.scheduledMinutes, utilization: utilizationOf(row.scheduledMinutes, row.actualMinutes) }))
    .sort((left, right) => naturalCompare(left.roomCode, right.roomCode));
}

/** Daily entries ordered by date, then room code. */
export function sortEntries(entries, roomCodeById = new Map()) {
  return [...entries].sort((left, right) => left.date.localeCompare(right.date) || naturalCompare(roomCodeById.get(left.roomId), roomCodeById.get(right.roomId)));
}
