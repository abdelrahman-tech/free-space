import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import {
  LIMITS, validateEmail, validatePassword, validateReportRange, validateRoomForm, validateScheduleForm, validateUserForm, validateUsername,
} from '../../../src/FreeSpace.Web/wwwroot/js/core/validate.js';

const validRoom = () => ({ code: 'LH-1', building: 'Science', floor: 1, capacity: 120, defaultDurationMinutes: 90, roomType: 'lectureHall', labType: '' });
const validSlot = () => ({
  roomId: '3f2504e0-4f89-11d3-9a0c-0305e82c3301', dayOfWeek: 'sunday', startTime: '09:00', endTime: '10:30', courseCode: 'CS101',
  effectiveFrom: '2026-09-01', effectiveTo: '2027-01-15',
});
const validInstructor = () => ({
  userType: 'instructor', username: 'dr.ahmed', fullName: 'Ahmed Ali', email: 'a@uni.edu', password: 'correct-horse-9', employeeId: 'E-100', title: 'doctor', department: 'CS',
});

describe('validatePassword', () => {
  it('accepts the minimum length of 8', () => assert.equal(validatePassword('a'.repeat(8)), null));
  it('rejects 7 characters', () => assert.match(validatePassword('a'.repeat(7)), /at least 8/));
  it('accepts the maximum length of 128', () => assert.equal(validatePassword('a'.repeat(128)), null));
  it('rejects 129 characters', () => assert.match(validatePassword('a'.repeat(129)), /at most 128/));
  it('rejects empty, whitespace-only and non-string values as required', () => {
    for (const bad of ['', '        ', null, undefined, 12345678]) assert.match(validatePassword(bad), /required/);
  });
  it('does not trim: surrounding spaces count towards the length', () => assert.equal(validatePassword('  abcd  '), null));
  it('uses the supplied label in the message', () => assert.match(validatePassword('', 'New password'), /^New password is required/));
});

describe('validateUsername', () => {
  it('accepts the shortest and longest legal names', () => {
    assert.equal(validateUsername('abc'), null);
    assert.equal(validateUsername('a'.repeat(64)), null);
  });
  it('rejects 2 and 65 characters', () => {
    assert.ok(validateUsername('ab'));
    assert.ok(validateUsername('a'.repeat(65)));
  });
  it('accepts dot, underscore and hyphen', () => assert.equal(validateUsername('a.b_c-d'), null));
  it('rejects spaces, @ and non-ASCII letters inside the name', () => {
    for (const bad of ['a b c', 'a@b.c', 'سارة_علي', 'a/b']) assert.ok(validateUsername(bad), bad);
  });
  it('trims surrounding whitespace before checking, like the server', () => assert.equal(validateUsername('  abc  '), null));
  it('requires a value', () => {
    for (const bad of ['', '   ', null, undefined]) assert.match(validateUsername(bad), /required/);
  });
});

describe('validateEmail', () => {
  it('treats a blank email as valid because it is optional', () => {
    for (const blank of ['', '   ', null, undefined]) assert.equal(validateEmail(blank), null);
  });
  it('accepts an ordinary address', () => assert.equal(validateEmail('a.b@uni.edu.eg'), null));
  it('rejects a missing @, a missing domain dot and embedded spaces', () => {
    for (const bad of ['plain', 'a@b', 'a b@c.d', '@c.d', 'a@.d']) assert.ok(validateEmail(bad), bad);
  });
  it('accepts exactly 254 characters and rejects 255', () => {
    const local = 'a'.repeat(254 - '@b.cd'.length);
    assert.equal(validateEmail(`${local}@b.cd`), null);
    assert.match(validateEmail(`${local}a@b.cd`), /at most 254/);
  });
  it('rejects two @ signs', () => assert.ok(validateEmail('a@b@c.d')));
  it('ignores surrounding whitespace', () => assert.equal(validateEmail('  a@b.cd  '), null));
});

describe('validateRoomForm: numeric fields', () => {
  it('accepts a valid lecture hall', () => assert.deepEqual(validateRoomForm(validRoom()), {}));
  it('accepts string numbers as they come from form inputs', () => {
    assert.deepEqual(validateRoomForm({ ...validRoom(), floor: '-5', capacity: '5000', defaultDurationMinutes: '480' }), {});
  });
  it('checks the floor boundaries -5 and 100 and rejects -6 and 101', () => {
    assert.deepEqual(validateRoomForm({ ...validRoom(), floor: -5 }), {});
    assert.deepEqual(validateRoomForm({ ...validRoom(), floor: 100 }), {});
    assert.ok(validateRoomForm({ ...validRoom(), floor: -6 }).floor);
    assert.ok(validateRoomForm({ ...validRoom(), floor: 101 }).floor);
  });
  it('checks the capacity boundaries 1 and 5000 and rejects 0 and 5001', () => {
    assert.deepEqual(validateRoomForm({ ...validRoom(), capacity: 1 }), {});
    assert.ok(validateRoomForm({ ...validRoom(), capacity: 0 }).capacity);
    assert.ok(validateRoomForm({ ...validRoom(), capacity: 5001 }).capacity);
  });
  it('checks the default duration boundaries 1 and 480 and rejects 0 and 481', () => {
    assert.deepEqual(validateRoomForm({ ...validRoom(), defaultDurationMinutes: 1 }), {});
    assert.ok(validateRoomForm({ ...validRoom(), defaultDurationMinutes: 0 }).defaultDurationMinutes);
    assert.ok(validateRoomForm({ ...validRoom(), defaultDurationMinutes: 481 }).defaultDurationMinutes);
  });
  it('rejects fractions, blanks and non-numeric text in numeric fields', () => {
    for (const bad of [1.5, '2.5', '', '   ', null, undefined, 'abc', Number.NaN, Number.POSITIVE_INFINITY]) {
      assert.ok(validateRoomForm({ ...validRoom(), capacity: bad }).capacity, String(bad));
    }
  });
  it('rejects exponent, hexadecimal and decimal-point spellings that Number() would silently accept', () => {
    for (const bad of ['1e1', '0x10', '1.0', '+', '--1', '1_0']) assert.ok(validateRoomForm({ ...validRoom(), capacity: bad }).capacity, bad);
  });
});

describe('validateRoomForm: text fields and combinations', () => {
  it('enforces the room code length of 32 and the allowed characters', () => {
    assert.deepEqual(validateRoomForm({ ...validRoom(), code: 'A'.repeat(32) }), {});
    assert.ok(validateRoomForm({ ...validRoom(), code: 'A'.repeat(33) }).code);
    for (const bad of ['-A1', '.A1', ' ', '', 'A/1', 'A1\u0000']) assert.ok(validateRoomForm({ ...validRoom(), code: bad }).code, JSON.stringify(bad));
  });
  it('allows spaces, dots, underscores and hyphens after the first character', () => assert.deepEqual(validateRoomForm({ ...validRoom(), code: 'Lab 1.A_b-c' }), {}));
  it('only validates the lab type for labs', () => {
    assert.deepEqual(validateRoomForm({ ...validRoom(), roomType: 'lectureHall', labType: 'x'.repeat(500) }), {});
    assert.ok(validateRoomForm({ ...validRoom(), roomType: 'lab', labType: 'x'.repeat(65) }).labType);
    assert.deepEqual(validateRoomForm({ ...validRoom(), roomType: 'lab', labType: 'x'.repeat(64) }), {});
  });
  it('reports every bad field at once', () => {
    const errors = validateRoomForm({ code: '', building: '', floor: '', capacity: '', defaultDurationMinutes: '', roomType: 'lab', labType: '' });
    assert.deepEqual(Object.keys(errors).sort(), ['building', 'capacity', 'code', 'defaultDurationMinutes', 'floor']);
  });
  it('enforces the building length of 64', () => {
    assert.deepEqual(validateRoomForm({ ...validRoom(), building: 'B'.repeat(64) }), {});
    assert.ok(validateRoomForm({ ...validRoom(), building: 'B'.repeat(65) }).building);
  });
});

describe('validateScheduleForm', () => {
  it('accepts a valid slot', () => assert.deepEqual(validateScheduleForm(validSlot()), {}));
  it('requires a room and a day', () => {
    const errors = validateScheduleForm({ ...validSlot(), roomId: '', dayOfWeek: '' });
    assert.deepEqual(Object.keys(errors).sort(), ['dayOfWeek', 'roomId']);
  });
  it('rejects a day name the API would not understand', () => {
    for (const bad of ['Sunday', 'sun', '0', 'funday']) assert.ok(validateScheduleForm({ ...validSlot(), dayOfWeek: bad }).dayOfWeek, bad);
  });
  it('rejects an end time equal to or before the start time', () => {
    assert.ok(validateScheduleForm({ ...validSlot(), startTime: '09:00', endTime: '09:00' }).endTime);
    assert.ok(validateScheduleForm({ ...validSlot(), startTime: '09:00', endTime: '08:59' }).endTime);
  });
  it('accepts a one-minute slot and the last minute of the day', () => {
    assert.deepEqual(validateScheduleForm({ ...validSlot(), startTime: '23:58', endTime: '23:59' }), {});
    assert.deepEqual(validateScheduleForm({ ...validSlot(), startTime: '00:00', endTime: '00:01' }), {});
  });
  it('rejects malformed times including 24:00 and 12:60', () => {
    for (const bad of ['24:00', '12:60', '9:00', '09:00:00', '', 'nine', null, undefined]) {
      assert.ok(validateScheduleForm({ ...validSlot(), startTime: bad }).startTime, String(bad));
    }
  });
  it('accepts a single-day range and rejects an end date before the start date', () => {
    assert.deepEqual(validateScheduleForm({ ...validSlot(), effectiveFrom: '2026-09-01', effectiveTo: '2026-09-01' }), {});
    assert.ok(validateScheduleForm({ ...validSlot(), effectiveFrom: '2026-09-02', effectiveTo: '2026-09-01' }).effectiveTo);
  });
  it('rejects impossible calendar dates instead of rolling them over', () => {
    for (const bad of ['2026-02-30', '2026-13-01', '2026-00-10', '2027-02-29', '2026-04-31']) {
      assert.ok(validateScheduleForm({ ...validSlot(), effectiveFrom: bad }).effectiveFrom, bad);
    }
  });
  it('accepts 29 February in a leap year', () => assert.deepEqual(validateScheduleForm({ ...validSlot(), effectiveFrom: '2028-02-29', effectiveTo: '2028-03-01' }), {}));
  it('enforces the course code length of 32 but allows it to be blank', () => {
    assert.deepEqual(validateScheduleForm({ ...validSlot(), courseCode: '' }), {});
    assert.deepEqual(validateScheduleForm({ ...validSlot(), courseCode: 'C'.repeat(32) }), {});
    assert.ok(validateScheduleForm({ ...validSlot(), courseCode: 'C'.repeat(33) }).courseCode);
  });
});

describe('validateReportRange', () => {
  it('accepts a one-day report', () => assert.deepEqual(validateReportRange({ from: '2026-11-06', to: '2026-11-06' }), {}));
  it('accepts exactly 366 days (inclusive) and rejects 367', () => {
    assert.deepEqual(validateReportRange({ from: '2027-01-01', to: '2027-12-31' }), {});
    assert.deepEqual(validateReportRange({ from: '2028-01-01', to: '2028-12-31' }), {});
    assert.match(validateReportRange({ from: '2028-01-01', to: '2029-01-01' }).to, /at most 366/);
  });
  it('rejects an end before the start', () => assert.ok(validateReportRange({ from: '2026-11-06', to: '2026-11-05' }).to));
  it('rejects missing and impossible dates', () => {
    assert.ok(validateReportRange({ from: '', to: '2026-01-01' }).from);
    assert.ok(validateReportRange({ from: '2026-02-30', to: '2026-03-01' }).from);
    assert.ok(validateReportRange({ from: '2026-01-01', to: undefined }).to);
  });
  it('enforces the server date window 2000-01-01..2100-12-31', () => {
    assert.deepEqual(validateReportRange({ from: '2000-01-01', to: '2000-01-31' }), {});
    assert.deepEqual(validateReportRange({ from: '2100-12-01', to: '2100-12-31' }), {});
    assert.ok(validateReportRange({ from: '1999-12-31', to: '2000-01-02' }).from);
    assert.ok(validateReportRange({ from: '2100-12-30', to: '2101-01-01' }).to);
  });
  it('counts days across a daylight-saving change correctly because it uses UTC dates', () => {
    assert.deepEqual(validateReportRange({ from: '2026-03-01', to: '2027-02-28' }), {});
  });
});

describe('validateUserForm', () => {
  it('accepts a valid instructor', () => assert.deepEqual(validateUserForm(validInstructor()), {}));
  it('accepts a valid admin without instructor fields', () => {
    assert.deepEqual(validateUserForm({ userType: 'admin', username: 'root.admin', fullName: 'Root', email: '', password: 'longenough1', office: '' }), {});
  });
  it('requires the instructor-only fields for instructors', () => {
    const errors = validateUserForm({ ...validInstructor(), employeeId: '', title: '' });
    assert.deepEqual(Object.keys(errors).sort(), ['employeeId', 'title']);
  });
  it('rejects an unknown user type and an unknown title', () => {
    assert.ok(validateUserForm({ ...validInstructor(), userType: 'student' }).userType);
    assert.ok(validateUserForm({ ...validInstructor(), title: 'professor' }).title);
  });
  it('does not require a password or username when editing', () => {
    assert.deepEqual(validateUserForm({ fullName: 'Ahmed Ali', email: '' }, { isCreate: false }), {});
  });
  it('still validates the name and email when editing', () => {
    const errors = validateUserForm({ fullName: '', email: 'nope' }, { isCreate: false });
    assert.deepEqual(Object.keys(errors).sort(), ['email', 'fullName']);
  });
  it('enforces the full name limit of 150', () => {
    assert.deepEqual(validateUserForm({ ...validInstructor(), fullName: 'N'.repeat(150) }), {});
    assert.ok(validateUserForm({ ...validInstructor(), fullName: 'N'.repeat(151) }).fullName);
  });
  it('accepts non-Latin full names', () => assert.deepEqual(validateUserForm({ ...validInstructor(), fullName: 'أحمد علي' }), {}));
  it('enforces employee id, department and office limits', () => {
    assert.ok(validateUserForm({ ...validInstructor(), employeeId: 'E'.repeat(33) }).employeeId);
    assert.ok(validateUserForm({ ...validInstructor(), department: 'D'.repeat(101) }).department);
    assert.ok(validateUserForm({ userType: 'admin', username: 'adm', fullName: 'A', password: 'longenough1', office: 'O'.repeat(101) }).office);
  });
  it('ignores instructor fields when creating an admin', () => {
    assert.deepEqual(validateUserForm({ userType: 'admin', username: 'adm', fullName: 'A', password: 'longenough1', employeeId: '', title: '' }), {});
  });
});

describe('LIMITS', () => {
  it('mirrors the server text limits', () => {
    assert.deepEqual([LIMITS.building, LIMITS.labType, LIMITS.courseCode, LIMITS.employeeId], [64, 64, 32, 32]);
    assert.deepEqual([LIMITS.fullName, LIMITS.department, LIMITS.office, LIMITS.deviceLabel], [150, 100, 100, 100]);
  });
  it('has a consistent range for every numeric limit', () => {
    assert.ok(LIMITS.floorMin < LIMITS.floorMax);
    assert.ok(LIMITS.durationMin < LIMITS.durationMax);
    assert.ok(LIMITS.passwordMin < LIMITS.passwordMax);
  });
  it('uses whole numbers only', () => {
    for (const [name, value] of Object.entries(LIMITS)) assert.ok(Number.isInteger(value), name);
  });
  it('mirrors the server limits', () => {
    assert.equal(LIMITS.roomCode, 32);
    assert.equal(LIMITS.floorMin, -5);
    assert.equal(LIMITS.floorMax, 100);
    assert.equal(LIMITS.capacityMax, 5000);
    assert.equal(LIMITS.durationMax, 480);
    assert.equal(LIMITS.passwordMin, 8);
    assert.equal(LIMITS.passwordMax, 128);
    assert.equal(LIMITS.email, 254);
  });
  it('is frozen so a page cannot loosen a rule by accident', () => assert.ok(Object.isFrozen(LIMITS)));
});
