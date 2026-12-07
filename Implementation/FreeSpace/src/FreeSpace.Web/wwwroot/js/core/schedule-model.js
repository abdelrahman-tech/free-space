// Pure helpers for the timetable page: ordering, grouping by weekday, and a pre-submit overlap check.
// The server stays the authority on overlaps (it re-checks inside the transaction); this only saves a round trip.

import { DAY_ORDER } from './format.js';
import { naturalCompare } from './room-model.js';

/** "09:00:00" and "09:00" both become "09:00". */
export function trimSeconds(time) {
  return typeof time === 'string' && /^\d{2}:\d{2}(:\d{2})?$/.test(time) ? time.slice(0, 5) : '';
}

export function slotTimeRange(slot) {
  const start = trimSeconds(slot.startTime);
  const end = trimSeconds(slot.endTime);
  return start && end ? `${start}–${end}` : '–';
}

const dayIndex = (day) => {
  const index = DAY_ORDER.indexOf(day);
  return index === -1 ? DAY_ORDER.length : index;
};

/** @param {Map<string, string>} roomCodeById */
export function compareSlots(left, right, roomCodeById = new Map()) {
  return dayIndex(left.dayOfWeek) - dayIndex(right.dayOfWeek)
    || trimSeconds(left.startTime).localeCompare(trimSeconds(right.startTime))
    || trimSeconds(left.endTime).localeCompare(trimSeconds(right.endTime))
    || naturalCompare(roomCodeById.get(left.roomId), roomCodeById.get(right.roomId))
    || naturalCompare(left.courseCode, right.courseCode);
}

export const sortSlots = (slots, roomCodeById = new Map()) => [...slots].sort((left, right) => compareSlots(left, right, roomCodeById));

/** @returns {{day: string, slots: object[]}[]} only the weekdays that have slots, in week order; unknown day codes come last */
export function groupSlotsByDay(slots, roomCodeById = new Map()) {
  const groups = new Map();
  for (const slot of sortSlots(slots, roomCodeById)) {
    if (!groups.has(slot.dayOfWeek)) groups.set(slot.dayOfWeek, []);
    groups.get(slot.dayOfWeek).push(slot);
  }
  return [...groups.entries()].map(([day, daySlots]) => ({ day, slots: daySlots }));
}

/** Same room, same weekday, overlapping times (touching at a boundary is fine) and overlapping date ranges. */
export function slotsOverlap(left, right) {
  if (left.roomId !== right.roomId || left.dayOfWeek !== right.dayOfWeek) return false;
  const [leftStart, leftEnd, rightStart, rightEnd] = [left.startTime, left.endTime, right.startTime, right.endTime].map(trimSeconds);
  if (!leftStart || !leftEnd || !rightStart || !rightEnd) return false;
  const timesOverlap = leftStart < rightEnd && rightStart < leftEnd;
  const datesOverlap = left.effectiveFrom <= right.effectiveTo && right.effectiveFrom <= left.effectiveTo;
  return timesOverlap && datesOverlap;
}

export const findOverlap = (candidate, existingSlots) => existingSlots.find((existing) => existing.id !== candidate.id && slotsOverlap(candidate, existing)) ?? null;
