import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import {
  findOverlap, groupSlotsByDay, slotsOverlap, slotTimeRange, sortSlots, trimSeconds,
} from '../../../src/FreeSpace.Web/wwwroot/js/core/schedule-model.js';

const slot = (overrides) => ({
  id: crypto.randomUUID(), roomId: 'room-a', dayOfWeek: 'sunday', startTime: '09:00:00', endTime: '10:30:00', courseCode: 'CS101',
  effectiveFrom: '2026-09-01', effectiveTo: '2027-01-15', ...overrides,
});

describe('trimSeconds', () => {
  it('drops the seconds the server adds', () => assert.equal(trimSeconds('09:05:00'), '09:05'));
  it('leaves HH:MM alone', () => assert.equal(trimSeconds('09:05'), '09:05'));
  it('rejects malformed text', () => {
    for (const bad of ['9:05', '09-05', '09:5', '0905', 'ab:cd', '09:05:0']) assert.equal(trimSeconds(bad), '', bad);
  });
  it('rejects non-strings', () => {
    for (const bad of [null, undefined, 905, {}]) assert.equal(trimSeconds(bad), '');
  });
  it('keeps midnight and the last minute', () => {
    assert.equal(trimSeconds('00:00:00'), '00:00');
    assert.equal(trimSeconds('23:59:00'), '23:59');
  });
});

describe('slotTimeRange', () => {
  it('joins start and end with an en dash', () => assert.equal(slotTimeRange(slot()), '09:00–10:30'));
  it('works for HH:MM input', () => assert.equal(slotTimeRange(slot({ startTime: '08:00', endTime: '09:00' })), '08:00–09:00'));
  it('shows a dash if either time is missing or malformed', () => {
    assert.equal(slotTimeRange(slot({ startTime: null })), '–');
    assert.equal(slotTimeRange(slot({ endTime: 'late' })), '–');
  });
  it('shows a dash when both are missing', () => assert.equal(slotTimeRange({}), '–'));
  it('handles a one-minute slot', () => assert.equal(slotTimeRange(slot({ startTime: '23:58', endTime: '23:59' })), '23:58–23:59'));
});

describe('sortSlots', () => {
  it('orders by weekday in week order, then start time', () => {
    const sorted = sortSlots([slot({ dayOfWeek: 'tuesday', startTime: '08:00:00' }), slot({ dayOfWeek: 'sunday', startTime: '11:00:00' }), slot({ dayOfWeek: 'sunday', startTime: '09:00:00' })]);
    assert.deepEqual(sorted.map((slot) => [slot.dayOfWeek, slot.startTime]), [['sunday', '09:00:00'], ['sunday', '11:00:00'], ['tuesday', '08:00:00']]);
  });
  it('compares times as clock times even when the seconds are missing on one side', () => {
    const sorted = sortSlots([slot({ startTime: '10:00' }), slot({ startTime: '09:30:00' })]);
    assert.equal(sorted[0].startTime, '09:30:00');
  });
  it('breaks ties by end time, then by natural room code', () => {
    const codes = new Map([['a', 'R2'], ['b', 'R10']]);
    const sorted = sortSlots([slot({ roomId: 'b' }), slot({ roomId: 'a' }), slot({ roomId: 'a', endTime: '09:30:00' })], codes);
    assert.deepEqual(sorted.map((slot) => [slot.roomId, slot.endTime]), [['a', '09:30:00'], ['a', '10:30:00'], ['b', '10:30:00']]);
  });
  it('puts unknown day codes last instead of failing', () => {
    const sorted = sortSlots([slot({ dayOfWeek: 'someday' }), slot({ dayOfWeek: 'saturday' })]);
    assert.equal(sorted.at(-1).dayOfWeek, 'someday');
  });
  it('does not change the input array', () => {
    const input = [slot({ startTime: '11:00:00' }), slot({ startTime: '08:00:00' })];
    sortSlots(input);
    assert.equal(input[0].startTime, '11:00:00');
  });
  it('handles an empty list', () => assert.deepEqual(sortSlots([]), []));
});

describe('groupSlotsByDay', () => {
  it('returns only the days that have slots, in week order', () => {
    const groups = groupSlotsByDay([slot({ dayOfWeek: 'thursday' }), slot({ dayOfWeek: 'sunday' })]);
    assert.deepEqual(groups.map((dayGroup) => dayGroup.day), ['sunday', 'thursday']);
  });
  it('sorts the slots inside each day', () => {
    const [group] = groupSlotsByDay([slot({ startTime: '12:00:00' }), slot({ startTime: '08:00:00' })]);
    assert.deepEqual(group.slots.map((slot) => slot.startTime), ['08:00:00', '12:00:00']);
  });
  it('keeps every slot exactly once', () => {
    const input = Array.from({ length: 12 }, (_, i) => slot({ dayOfWeek: ['sunday', 'monday', 'friday'][i % 3], startTime: `${String(8 + (i % 5)).padStart(2, '0')}:00:00` }));
    assert.equal(groupSlotsByDay(input).flatMap((dayGroup) => dayGroup.slots).length, 12);
  });
  it('groups unknown day codes at the end under their own name', () => {
    const groups = groupSlotsByDay([slot({ dayOfWeek: 'weekend' }), slot({ dayOfWeek: 'monday' })]);
    assert.deepEqual(groups.map((dayGroup) => dayGroup.day), ['monday', 'weekend']);
  });
  it('returns no groups for no slots', () => assert.deepEqual(groupSlotsByDay([]), []));
});

describe('slotsOverlap', () => {
  it('detects overlapping times in the same room, day and dates', () => assert.equal(slotsOverlap(slot(), slot({ startTime: '10:00:00', endTime: '11:00:00' })), true));
  it('does not treat touching boundaries as an overlap', () => {
    assert.equal(slotsOverlap(slot(), slot({ startTime: '10:30:00', endTime: '11:30:00' })), false);
    assert.equal(slotsOverlap(slot(), slot({ startTime: '08:00:00', endTime: '09:00:00' })), false);
  });
  it('detects one slot containing another', () => assert.equal(slotsOverlap(slot(), slot({ startTime: '09:30:00', endTime: '10:00:00' })), true));
  it('ignores different rooms and different weekdays', () => {
    assert.equal(slotsOverlap(slot(), slot({ roomId: 'room-b' })), false);
    assert.equal(slotsOverlap(slot(), slot({ dayOfWeek: 'monday' })), false);
  });
  it('needs the date ranges to intersect, including the shared boundary day', () => {
    assert.equal(slotsOverlap(slot(), slot({ effectiveFrom: '2027-01-15', effectiveTo: '2027-06-01' })), true);
    assert.equal(slotsOverlap(slot(), slot({ effectiveFrom: '2027-01-16', effectiveTo: '2027-06-01' })), false);
    assert.equal(slotsOverlap(slot(), slot({ effectiveFrom: '2026-01-01', effectiveTo: '2026-08-31' })), false);
  });
  it('compares HH:MM and HH:MM:SS times consistently', () => assert.equal(slotsOverlap(slot({ startTime: '09:00', endTime: '10:00' }), slot({ startTime: '09:59:00', endTime: '11:00:00' })), true));
  it('is symmetric', () => {
    const [a, b] = [slot(), slot({ startTime: '10:00:00', endTime: '11:00:00' })];
    assert.equal(slotsOverlap(a, b), slotsOverlap(b, a));
  });
  it('treats unreadable times as "no overlap" rather than guessing', () => assert.equal(slotsOverlap(slot({ startTime: null }), slot()), false));
});

describe('findOverlap', () => {
  it('returns the first conflicting slot', () => {
    const clash = slot({ startTime: '10:00:00', endTime: '11:00:00' });
    assert.equal(findOverlap(slot(), [slot({ dayOfWeek: 'monday' }), clash]), clash);
  });
  it('returns null when nothing conflicts', () => assert.equal(findOverlap(slot(), [slot({ dayOfWeek: 'monday' }), slot({ roomId: 'room-b' })]), null));
  it('does not report a slot as clashing with itself', () => {
    const existing = slot();
    assert.equal(findOverlap(existing, [existing]), null);
  });
  it('returns null for an empty timetable', () => assert.equal(findOverlap(slot(), []), null));
  it('finds a clash with a slot whose id differs but everything else is the same', () => assert.notEqual(findOverlap(slot(), [slot()]), null));
});
