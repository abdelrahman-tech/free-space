import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import {
  applyRoomEvent, compareRooms, filterRooms, listBuildings, naturalCompare, sortRooms, summarizeRooms,
} from '../../../src/FreeSpace.Web/wwwroot/js/core/room-model.js';

const room = (overrides) => ({
  id: crypto.randomUUID(), code: 'LH-1', building: 'Science', floor: 1, capacity: 100, roomType: 'lectureHall', status: 'available',
  occupiedByName: null, occupiedByTitle: null, occupiedSince: null, occupiedUntil: null, ...overrides,
});

describe('naturalCompare', () => {
  it('orders embedded numbers numerically', () => assert.ok(naturalCompare('LH-2', 'LH-10') < 0));
  it('ignores case', () => assert.equal(naturalCompare('lab-a', 'LAB-A'), 0));
  it('treats null and undefined as empty', () => assert.equal(naturalCompare(null, undefined), 0));
  it('puts an empty string first', () => assert.ok(naturalCompare('', 'A') < 0));
  it('is antisymmetric', () => assert.equal(Math.sign(naturalCompare('B3', 'B20')), -Math.sign(naturalCompare('B20', 'B3'))));
});

describe('compareRooms and sortRooms', () => {
  it('orders by building first', () => assert.ok(compareRooms(room({ building: 'Arts' }), room({ building: 'Science' })) < 0));
  it('then by floor numerically, with basements first', () => assert.ok(compareRooms(room({ floor: -1 }), room({ floor: 0 })) < 0));
  it('then by natural room code', () => assert.ok(compareRooms(room({ code: 'R2' }), room({ code: 'R10' })) < 0));
  it('sorts a list without mutating the input', () => {
    const input = [room({ code: 'B' }), room({ code: 'A' })];
    const sorted = sortRooms(input);
    assert.deepEqual(sorted.map((listedRoom) => listedRoom.code), ['A', 'B']);
    assert.deepEqual(input.map((listedRoom) => listedRoom.code), ['B', 'A']);
  });
  it('is stable for identical keys', () => {
    const first = room({ id: '1' });
    const second = room({ id: '2' });
    assert.deepEqual(sortRooms([first, second]).map((listedRoom) => listedRoom.id), ['1', '2']);
  });
  it('handles an empty list', () => assert.deepEqual(sortRooms([]), []));
});

describe('filterRooms', () => {
  const rooms = [
    room({ code: 'LH-1', building: 'Science', status: 'occupied', occupiedByName: 'Ahmed Ali' }),
    room({ code: 'LAB-2', building: 'Science', roomType: 'lab' }),
    room({ code: 'AUD-1', building: 'Arts' }),
  ];
  it('returns everything with no criteria', () => assert.equal(filterRooms(rooms).length, 3));
  it('filters by status', () => assert.deepEqual(filterRooms(rooms, { status: 'occupied' }).map((listedRoom) => listedRoom.code), ['LH-1']));
  it('filters by type', () => assert.deepEqual(filterRooms(rooms, { type: 'lab' }).map((listedRoom) => listedRoom.code), ['LAB-2']));
  it('filters by building', () => assert.equal(filterRooms(rooms, { building: 'Arts' }).length, 1));
  it('matches text against code, building and occupant, ignoring case', () => {
    assert.equal(filterRooms(rooms, { text: 'lab' }).length, 1);
    assert.equal(filterRooms(rooms, { text: 'ARTS' }).length, 1);
    assert.equal(filterRooms(rooms, { text: 'ahmed' }).length, 1);
  });
  it('requires every word to match', () => {
    assert.equal(filterRooms(rooms, { text: 'science lab' }).length, 1);
    assert.equal(filterRooms(rooms, { text: 'arts lab' }).length, 0);
  });
  it('combines all criteria', () => assert.equal(filterRooms(rooms, { text: 'science', status: 'available', type: 'lab' }).length, 1));
  it('treats blank text as no filter', () => assert.equal(filterRooms(rooms, { text: '   ' }).length, 3));
  it('does not throw on null occupant names', () => assert.doesNotThrow(() => filterRooms(rooms, { text: 'x' })));
  it('treats an empty criterion like "all", which is what the board\u2019s select boxes send', () => {
    assert.equal(filterRooms(rooms, { text: '', status: '', type: '', building: '' }).length, 3);
    assert.equal(filterRooms(rooms, { status: 'all', type: 'all', building: 'all' }).length, 3);
    assert.equal(filterRooms(rooms, { status: null, type: undefined }).length, 3);
  });
});

describe('summarizeRooms', () => {
  it('counts available and occupied rooms', () => {
    const result = summarizeRooms([room({ status: 'occupied' }), room(), room()]);
    assert.deepEqual(result, { total: 3, occupied: 1, available: 2 });
  });
  it('handles an empty list', () => assert.deepEqual(summarizeRooms([]), { total: 0, occupied: 0, available: 0 }));
  it('handles all occupied', () => assert.equal(summarizeRooms([room({ status: 'occupied' }), room({ status: 'occupied' })]).available, 0));
  it('handles all available', () => assert.equal(summarizeRooms([room(), room()]).occupied, 0));
  it('always satisfies available + occupied = total', () => {
    const rooms = Array.from({ length: 17 }, (_, i) => room({ status: i % 3 === 0 ? 'occupied' : 'available' }));
    const { total, occupied, available } = summarizeRooms(rooms);
    assert.equal(occupied + available, total);
  });
});

describe('listBuildings', () => {
  it('returns distinct buildings in natural order', () => {
    assert.deepEqual(listBuildings([room({ building: 'B10' }), room({ building: 'B2' }), room({ building: 'B2' })]), ['B2', 'B10']);
  });
  it('handles an empty list', () => assert.deepEqual(listBuildings([]), []));
  it('keeps buildings that differ only by case apart', () => assert.equal(listBuildings([room({ building: 'a' }), room({ building: 'A' })]).length, 2));
  it('returns one entry for one building', () => assert.deepEqual(listBuildings([room(), room()]), ['Science']));
  it('does not mutate its input', () => {
    const input = [room({ building: 'Z' }), room({ building: 'A' })];
    listBuildings(input);
    assert.equal(input[0].building, 'Z');
  });
});

describe('applyRoomEvent', () => {
  it('updates the status of a known room', () => {
    const target = room();
    const { rooms, known } = applyRoomEvent([target], { roomId: target.id, status: 'occupied' });
    assert.equal(known, true);
    assert.equal(rooms[0].status, 'occupied');
  });
  it('clears the occupant when the room becomes available', () => {
    const target = room({ status: 'occupied', occupiedByName: 'Ahmed', occupiedByTitle: 'doctor', occupiedSince: 'x', occupiedUntil: 'y' });
    const { rooms } = applyRoomEvent([target], { roomId: target.id, status: 'available' });
    assert.deepEqual([rooms[0].occupiedByName, rooms[0].occupiedByTitle, rooms[0].occupiedSince, rooms[0].occupiedUntil], [null, null, null, null]);
  });
  it('reports an unknown room so the caller can refetch', () => {
    const { rooms, known } = applyRoomEvent([room()], { roomId: 'nope', status: 'occupied' });
    assert.equal(known, false);
    assert.equal(rooms.length, 1);
  });
  it('does not mutate the original list or room', () => {
    const target = room();
    const list = [target];
    applyRoomEvent(list, { roomId: target.id, status: 'occupied' });
    assert.equal(list[0], target);
    assert.equal(target.status, 'available');
  });
  it('only changes the targeted room', () => {
    const [a, b] = [room(), room()];
    const { rooms } = applyRoomEvent([a, b], { roomId: b.id, status: 'occupied' });
    assert.equal(rooms[0], a);
  });
  it('keeps the occupant details when a room becomes occupied (the refetch fills them in)', () => {
    const target = room();
    const { rooms } = applyRoomEvent([target], { roomId: target.id, status: 'occupied' });
    assert.equal(rooms[0].occupiedByName, null);
  });
});
