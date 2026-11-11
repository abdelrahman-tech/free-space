import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import {
  dayLabel, deviceStatusLabel, floorLabel, permissionLabel, userTypeLabel, formatClock, formatCountdown, formatDate, formatDateTime, formatDuration, formatEndsIn, formatSignedDuration,
  occupantLabel, percent, roomTypeLabel, shortFingerprint, statusLabel, titleLabel,
} from '../../../src/FreeSpace.Web/wwwroot/js/core/format.js';

const CAIRO = { timeZone: 'Africa/Cairo' };

describe('formatClock', () => {
  it('formats a time in the requested zone', () => assert.equal(formatClock('2026-11-06T12:05:00Z', CAIRO), '14:05'));
  it('uses 24-hour time with leading zeros', () => assert.equal(formatClock('2026-11-06T05:03:00Z', { timeZone: 'UTC' }), '05:03'));
  it('shows midnight as 00:00, not 24:00', () => assert.equal(formatClock('2026-11-06T00:00:00Z', { timeZone: 'UTC' }), '00:00'));
  it('shows the last minute of the day as 23:59', () => assert.equal(formatClock('2026-11-06T23:59:59Z', { timeZone: 'UTC' }), '23:59'));
  it('accepts a Date object', () => assert.equal(formatClock(new Date('2026-11-06T09:30:00Z'), { timeZone: 'UTC' }), '09:30'));
  it('shows a dash for null, empty and invalid input', () => {
    for (const bad of [null, undefined, '', 'not a date']) assert.equal(formatClock(bad), '–');
  });
});

describe('formatDate', () => {
  it('formats a calendar date with its weekday', () => assert.equal(formatDate('2026-11-06'), 'Fri 6 Nov 2026'));
  it('does not shift the day with the machine time zone', () => assert.equal(formatDate('2026-01-01'), 'Thu 1 Jan 2026'));
  it('handles a leap day', () => assert.equal(formatDate('2028-02-29'), 'Tue 29 Feb 2028'));
  it('rejects a day that does not exist instead of rolling over', () => assert.equal(formatDate('2026-02-30'), '–'));
  it('rejects malformed text', () => {
    for (const bad of ['2026-1-1', '06/11/2026', '', 'x']) assert.equal(formatDate(bad), '–');
  });
  it('rejects null and undefined', () => {
    assert.equal(formatDate(null), '–');
    assert.equal(formatDate(undefined), '–');
  });
});

describe('formatDateTime', () => {
  it('combines the date and the clock time', () => assert.equal(formatDateTime('2026-11-06T12:05:00Z', CAIRO), '6 Nov 2026, 14:05'));
  it('moves to the next day when the zone crosses midnight', () => assert.equal(formatDateTime('2026-11-06T22:30:00Z', CAIRO), '7 Nov 2026, 00:30'));
  it('shows a dash for invalid input', () => assert.equal(formatDateTime('garbage'), '–'));
  it('shows a dash for null', () => assert.equal(formatDateTime(null), '–'));
  it('uses UTC when asked', () => assert.equal(formatDateTime('2026-12-31T23:59:00Z', { timeZone: 'UTC' }), '31 Dec 2026, 23:59'));
});

describe('formatDuration', () => {
  it('shows minutes below an hour', () => assert.equal(formatDuration(45), '45 min'));
  it('shows whole hours without a minutes part', () => assert.equal(formatDuration(120), '2 h'));
  it('shows hours and minutes together', () => assert.equal(formatDuration(95), '1 h 35 min'));
  it('shows zero minutes', () => assert.equal(formatDuration(0), '0 min'));
  it('handles the maximum default duration of eight hours', () => assert.equal(formatDuration(480), '8 h'));
  it('rounds fractional minutes', () => assert.equal(formatDuration(59.6), '1 h'));
  it('shows a dash for negative, NaN and infinite input', () => {
    for (const bad of [-1, Number.NaN, Number.POSITIVE_INFINITY]) assert.equal(formatDuration(bad), '–');
  });
});

describe('formatSignedDuration', () => {
  it('shows a plus sign for positive differences', () => assert.equal(formatSignedDuration(65), '+1 h 5 min'));
  it('shows a real minus sign (U+2212) for negative differences', () => assert.equal(formatSignedDuration(-30), '\u221230 min'));
  it('shows zero without a sign', () => assert.equal(formatSignedDuration(0), '0 min'));
  it('does not show "-0 min" for tiny negative values that round to zero', () => assert.equal(formatSignedDuration(-0.2), '0 min'));
  it('rounds fractional minutes', () => assert.equal(formatSignedDuration(-89.6), '\u22121 h 30 min'));
  it('shows a dash for NaN and infinity', () => {
    assert.equal(formatSignedDuration(Number.NaN), '\u2013');
    assert.equal(formatSignedDuration(Number.NEGATIVE_INFINITY), '\u2013');
  });
});

describe('formatEndsIn', () => {
  const now = Date.parse('2026-11-06T10:00:00Z');
  it('shows minutes remaining, rounding up', () => assert.equal(formatEndsIn('2026-11-06T10:22:10Z', now), 'ends in 23 min'));
  it('shows hours and minutes', () => assert.equal(formatEndsIn('2026-11-06T11:05:00Z', now), 'ends in 1 h 5 min'));
  it('shows "under 1 min" for the last seconds', () => assert.equal(formatEndsIn('2026-11-06T10:00:30Z', now), 'ends in under 1 min'));
  it('shows "ending now" exactly at the end and after it', () => {
    assert.equal(formatEndsIn('2026-11-06T10:00:00Z', now), 'ending now');
    assert.equal(formatEndsIn('2026-11-06T09:00:00Z', now), 'ending now');
  });
  it('shows exactly one minute as 1 min', () => assert.equal(formatEndsIn('2026-11-06T10:01:00Z', now), 'ends in 1 min'));
  it('returns an empty string without an end time', () => {
    assert.equal(formatEndsIn(null, now), '');
    assert.equal(formatEndsIn('nonsense', now), '');
  });
});

describe('formatCountdown', () => {
  it('formats under an hour as mm:ss', () => assert.equal(formatCountdown(754_000), '12:34'));
  it('formats an hour or more as h:mm:ss', () => assert.equal(formatCountdown(3_723_000), '1:02:03'));
  it('rounds partial seconds up so it never shows 00:00 early', () => assert.equal(formatCountdown(100), '00:01'));
  it('clamps negative time to zero', () => assert.equal(formatCountdown(-5000), '00:00'));
  it('shows zero as 00:00', () => assert.equal(formatCountdown(0), '00:00'));
  it('shows placeholders for non-finite input', () => {
    assert.equal(formatCountdown(Number.NaN), '--:--');
    assert.equal(formatCountdown(undefined), '--:--');
  });
});

describe('titleLabel and occupantLabel', () => {
  it('maps the API titles to short prefixes', () => {
    assert.equal(titleLabel('doctor'), 'Dr.');
    assert.equal(titleLabel('teachingAssistant'), 'TA');
  });
  it('returns an empty prefix for unknown or missing titles', () => {
    for (const unknown of [null, undefined, '', 'professor']) assert.equal(titleLabel(unknown), '');
  });
  it('prefixes the name with the title', () => assert.equal(occupantLabel('Ahmed Ali', 'doctor'), 'Dr. Ahmed Ali'));
  it('omits the prefix when there is no title', () => assert.equal(occupantLabel('Sara', null), 'Sara'));
  it('trims the name and returns empty for blank names', () => {
    assert.equal(occupantLabel('  Sara  ', 'teachingAssistant'), 'TA Sara');
    assert.equal(occupantLabel('   ', 'doctor'), '');
    assert.equal(occupantLabel(null, 'doctor'), '');
  });
  it('keeps non-Latin names intact', () => assert.equal(occupantLabel('أحمد علي', 'doctor'), 'Dr. أحمد علي'));
});

describe('labels', () => {
  it('names room types', () => {
    assert.equal(roomTypeLabel('lectureHall'), 'Lecture hall');
    assert.equal(roomTypeLabel('lab'), 'Lab');
  });
  it('names room statuses', () => {
    assert.equal(statusLabel('available'), 'Available');
    assert.equal(statusLabel('occupied'), 'Occupied');
  });
  it('names device statuses', () => {
    assert.equal(deviceStatusLabel('pending'), 'Awaiting approval');
    assert.equal(deviceStatusLabel('approved'), 'Approved');
    assert.equal(deviceStatusLabel('revoked'), 'Revoked');
  });
  it('names the days of the week', () => {
    assert.equal(dayLabel('sunday'), 'Sunday');
    assert.equal(dayLabel('saturday'), 'Saturday');
  });
  it('names permissions in plain words', () => {
    assert.equal(permissionLabel('VIEW_ROOMS'), 'See live room availability');
    assert.equal(permissionLabel('MANAGE_USERS'), 'Manage user accounts');
  });
  it('names user types and falls back to the raw code', () => {
    assert.equal(userTypeLabel('instructor'), 'Instructor');
    assert.equal(userTypeLabel('admin'), 'Administrator');
    assert.equal(permissionLabel('NEW_THING'), 'NEW_THING');
    assert.equal(userTypeLabel(null), '');
  });
  it('falls back to the raw value for unknown codes instead of showing "undefined"', () => {
    assert.equal(roomTypeLabel('auditorium'), 'auditorium');
    assert.equal(statusLabel(undefined), '');
    assert.equal(dayLabel(null), '');
  });
});

describe('floorLabel', () => {
  it('labels positive floors', () => assert.equal(floorLabel(3), 'Floor 3'));
  it('labels the ground floor', () => assert.equal(floorLabel(0), 'Ground floor'));
  it('labels basements', () => {
    assert.equal(floorLabel(-1), 'Basement 1');
    assert.equal(floorLabel(-5), 'Basement 5');
  });
  it('handles the tallest allowed floor', () => assert.equal(floorLabel(100), 'Floor 100'));
  it('shows a dash for non-integers', () => {
    for (const bad of [1.5, '2', null, undefined, Number.NaN]) assert.equal(floorLabel(bad), '–');
  });
});

describe('percent', () => {
  it('rounds to a whole percent', () => assert.equal(percent(0.5), '50%'));
  it('shows zero', () => assert.equal(percent(0), '0%'));
  it('rounds half up like a person would expect', () => assert.equal(percent(0.666), '67%'));
  it('does not clamp use above the scheduled time', () => assert.equal(percent(1.25), '125%'));
  it('shows a dash for NaN and infinity', () => {
    assert.equal(percent(Number.NaN), '–');
    assert.equal(percent(Number.POSITIVE_INFINITY), '–');
  });
});

describe('shortFingerprint', () => {
  const full = '967f944d486aebc01234567890abcdef967f944d486aebc01234567890abcdef';
  it('keeps twelve digits in three groups of four', () => assert.equal(shortFingerprint(full), '967f 944d 486a'));
  it('shows a short value completely', () => assert.equal(shortFingerprint('abcdef'), 'abcd ef'));
  it('has no trailing space when the length is a multiple of four', () => assert.equal(shortFingerprint('abcd1234'), 'abcd 1234'));
  it('lower-cases and trims', () => assert.equal(shortFingerprint('  ABCD1234EF56  '), 'abcd 1234 ef56'));
  it('drops anything that is not a hex digit', () => assert.equal(shortFingerprint('ab:cd-12 34'), 'abcd 1234'));
  it('returns an empty string for non-text and empty input', () => {
    for (const bad of ['', null, undefined, 42, {}]) assert.equal(shortFingerprint(bad), '');
  });
  it('never returns more than twelve digits', () => assert.equal(shortFingerprint(full).replaceAll(' ', '').length, 12));
});
