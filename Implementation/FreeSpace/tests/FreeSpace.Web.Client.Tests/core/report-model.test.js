import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import {
  aggregateByRoom, defaultReportRange, isoDateLocal, shiftIsoDate, sortEntries, totalsOf, utilizationOf,
} from '../../../src/FreeSpace.Web/wwwroot/js/core/report-model.js';
import { validateReportRange } from '../../../src/FreeSpace.Web/wwwroot/js/core/validate.js';

const entry = (overrides) => ({ roomId: 'a', date: '2026-11-01', scheduledMinutes: 60, actualMinutes: 30, varianceMinutes: -30, ...overrides });

describe('isoDateLocal', () => {
  it('formats the local calendar date with zero padding', () => assert.equal(isoDateLocal(new Date(2026, 0, 5, 12)), '2026-01-05'));
  it('uses the local date late in the evening, not the UTC date', () => assert.equal(isoDateLocal(new Date(2026, 10, 7, 23, 59, 59)), '2026-11-07'));
  it('uses the local date just after midnight', () => assert.equal(isoDateLocal(new Date(2026, 10, 7, 0, 0, 1)), '2026-11-07'));
  it('handles the last day of the year', () => assert.equal(isoDateLocal(new Date(2026, 11, 31, 23, 0)), '2026-12-31'));
  it('handles a leap day', () => assert.equal(isoDateLocal(new Date(2028, 1, 29, 8)), '2028-02-29'));
  it('defaults to now and returns a valid date', () => assert.match(isoDateLocal(), /^\d{4}-\d{2}-\d{2}$/));
});

describe('shiftIsoDate', () => {
  it('moves forward and backward within a month', () => {
    assert.equal(shiftIsoDate('2026-11-07', 3), '2026-11-10');
    assert.equal(shiftIsoDate('2026-11-07', -6), '2026-11-01');
  });
  it('crosses month and year boundaries', () => {
    assert.equal(shiftIsoDate('2026-01-01', -1), '2025-12-31');
    assert.equal(shiftIsoDate('2026-12-31', 1), '2027-01-01');
  });
  it('knows about leap days', () => {
    assert.equal(shiftIsoDate('2028-03-01', -1), '2028-02-29');
    assert.equal(shiftIsoDate('2027-03-01', -1), '2027-02-28');
  });
  it('shifting by zero returns the same date', () => assert.equal(shiftIsoDate('2026-11-07', 0), '2026-11-07'));
  it('is not disturbed by daylight-saving boundaries', () => {
    assert.equal(shiftIsoDate('2026-03-28', 2), '2026-03-30');
    assert.equal(shiftIsoDate('2026-10-24', 2), '2026-10-26');
  });
  it('handles large shifts', () => assert.equal(shiftIsoDate('2026-01-01', 365), '2027-01-01'));
});

describe('defaultReportRange', () => {
  it('covers the requested number of days ending today, inclusive', () => assert.deepEqual(defaultReportRange('2026-11-30', 30), { from: '2026-11-01', to: '2026-11-30' }));
  it('defaults to 30 days', () => assert.deepEqual(defaultReportRange('2026-11-07'), { from: '2026-10-09', to: '2026-11-07' }));
  it('a one-day range starts and ends today', () => assert.deepEqual(defaultReportRange('2026-11-07', 1), { from: '2026-11-07', to: '2026-11-07' }));
  it('crosses a year boundary', () => assert.deepEqual(defaultReportRange('2027-01-10', 30), { from: '2026-12-12', to: '2027-01-10' }));
  it('is accepted by the form validation for the default and for the 366-day maximum', () => {
    assert.deepEqual(validateReportRange(defaultReportRange('2026-11-07')), {});
    assert.deepEqual(validateReportRange(defaultReportRange('2026-11-07', 366)), {});
    assert.ok(validateReportRange(defaultReportRange('2026-11-07', 367)).to);
  });
});

describe('totalsOf', () => {
  it('sums scheduled and actual minutes and derives the variance', () => assert.deepEqual(totalsOf([entry(), entry({ scheduledMinutes: 30, actualMinutes: 45 })]), { scheduledMinutes: 90, actualMinutes: 75, varianceMinutes: -15 }));
  it('is all zero for no entries', () => assert.deepEqual(totalsOf([]), { scheduledMinutes: 0, actualMinutes: 0, varianceMinutes: 0 }));
  it('handles unscheduled use (actual without schedule)', () => assert.equal(totalsOf([entry({ scheduledMinutes: 0, actualMinutes: 50 })]).varianceMinutes, 50));
  it('handles a single entry', () => assert.equal(totalsOf([entry()]).actualMinutes, 30));
  it('does not overflow on a year of entries for many rooms', () => assert.equal(totalsOf(Array.from({ length: 366 * 200 }, () => entry({ scheduledMinutes: 480, actualMinutes: 480 }))).scheduledMinutes, 366 * 200 * 480));
});

describe('utilizationOf', () => {
  it('is actual divided by scheduled', () => assert.equal(utilizationOf(200, 50), 0.25));
  it('is null when nothing was scheduled, so it is not shown as 0%', () => assert.equal(utilizationOf(0, 90), null));
  it('is 0 when scheduled time was entirely unused', () => assert.equal(utilizationOf(60, 0), 0));
  it('can exceed 1 for use beyond the timetable', () => assert.equal(utilizationOf(60, 90), 1.5));
  it('is exactly 1 when use matches the timetable', () => assert.equal(utilizationOf(480, 480), 1));
});

describe('aggregateByRoom', () => {
  const codes = new Map([['a', 'R2'], ['b', 'R10']]);
  it('sums the days of each room', () => {
    const rows = aggregateByRoom([entry(), entry({ date: '2026-11-02', scheduledMinutes: 120, actualMinutes: 120 })], codes);
    assert.deepEqual([rows[0].scheduledMinutes, rows[0].actualMinutes, rows[0].days], [180, 150, 2]);
  });
  it('derives variance and utilization per room', () => {
    const [row] = aggregateByRoom([entry({ scheduledMinutes: 100, actualMinutes: 25 })], codes);
    assert.equal(row.varianceMinutes, -75);
    assert.equal(row.utilization, 0.25);
  });
  it('orders rooms by natural code, so R2 comes before R10', () => assert.deepEqual(aggregateByRoom([entry({ roomId: 'b' }), entry({ roomId: 'a' })], codes).map((roomTotal) => roomTotal.roomCode), ['R2', 'R10']));
  it('labels rooms that no longer exist', () => assert.equal(aggregateByRoom([entry({ roomId: 'gone' })], codes)[0].roomCode, 'Removed room'));
  it('gives null utilization for rooms with no schedule', () => assert.equal(aggregateByRoom([entry({ scheduledMinutes: 0, actualMinutes: 40 })], codes)[0].utilization, null));
  it('returns no rows for no entries', () => assert.deepEqual(aggregateByRoom([], codes), []));
  it('preserves the grand totals', () => {
    const entries = [entry(), entry({ roomId: 'b', actualMinutes: 10 }), entry({ roomId: 'b', date: '2026-11-02', scheduledMinutes: 5 })];
    const rows = aggregateByRoom(entries, codes);
    assert.equal(rows.reduce((sum, r) => sum + r.scheduledMinutes, 0), totalsOf(entries).scheduledMinutes);
    assert.equal(rows.reduce((sum, r) => sum + r.actualMinutes, 0), totalsOf(entries).actualMinutes);
  });
});

describe('sortEntries', () => {
  const codes = new Map([['a', 'R2'], ['b', 'R10']]);
  it('orders by date first', () => assert.deepEqual(sortEntries([entry({ date: '2026-11-03' }), entry({ date: '2026-11-01' })], codes).map((reportEntry) => reportEntry.date), ['2026-11-01', '2026-11-03']));
  it('then by natural room code', () => assert.deepEqual(sortEntries([entry({ roomId: 'b' }), entry({ roomId: 'a' })], codes).map((reportEntry) => reportEntry.roomId), ['a', 'b']));
  it('does not change its input', () => {
    const input = [entry({ date: '2026-11-03' }), entry({ date: '2026-11-01' })];
    sortEntries(input, codes);
    assert.equal(input[0].date, '2026-11-03');
  });
  it('handles no entries', () => assert.deepEqual(sortEntries([]), []));
  it('keeps same-day, same-room entries in their original order', () => {
    const first = entry({ scheduledMinutes: 1 });
    const second = entry({ scheduledMinutes: 2 });
    assert.deepEqual(sortEntries([first, second], codes).map((reportEntry) => reportEntry.scheduledMinutes), [1, 2]);
  });
});
