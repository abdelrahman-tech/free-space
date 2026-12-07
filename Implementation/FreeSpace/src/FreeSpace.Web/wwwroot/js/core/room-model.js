// Pure board logic: ordering, filtering, summarising and applying live events to a list of RoomStatusDto objects.

const collator = new Intl.Collator('en', { numeric: true, sensitivity: 'base' });

/** Natural ordering: "LH-2" sorts before "LH-10", and case is ignored. */
export const naturalCompare = (left, right) => collator.compare(String(left ?? ''), String(right ?? ''));

export function compareRooms(a, b) {
  return naturalCompare(a.building, b.building) || (a.floor - b.floor) || naturalCompare(a.code, b.code);
}

/** @returns a new array ordered by building, floor, then room code */
export const sortRooms = (rooms) => [...rooms].sort(compareRooms);

/**
 * @param {Array} rooms
 * @param {{text?: string, status?: string, type?: string, building?: string}} criteria empty or "all" means no restriction
 */
export function filterRooms(rooms, { text = '', status = '', type = '', building = '' } = {}) {
  const words = String(text ?? '').toLowerCase().split(/\s+/).filter(Boolean);
  const unrestricted = (criterion) => criterion === '' || criterion === 'all' || criterion === null || criterion === undefined;
  return rooms.filter((room) => {
    if (!unrestricted(status) && room.status !== status) return false;
    if (!unrestricted(type) && room.roomType !== type) return false;
    if (!unrestricted(building) && room.building !== building) return false;
    if (words.length === 0) return true;
    const haystack = `${room.code} ${room.building} ${room.occupiedByName ?? ''}`.toLowerCase();
    return words.every((word) => haystack.includes(word));
  });
}

export function summarizeRooms(rooms) {
  const occupied = rooms.filter((room) => room.status === 'occupied').length;
  return { total: rooms.length, occupied, available: rooms.length - occupied };
}

/** @returns {string[]} the distinct buildings in natural order */
export const listBuildings = (rooms) => [...new Set(rooms.map((room) => room.building))].sort(naturalCompare);

/**
 * Applies a live "room" event for instant feedback; the board then refetches for occupant details.
 * @returns {{rooms: Array, known: boolean}} known=false when the room is not in the list (a new room: refetch)
 */
export function applyRoomEvent(rooms, event) {
  const index = rooms.findIndex((room) => room.id === event.roomId);
  if (index < 0) return { rooms, known: false };
  const current = rooms[index];
  const updated = { ...current, status: event.status };
  if (event.status === 'available') {
    updated.occupiedByName = null;
    updated.occupiedByTitle = null;
    updated.occupiedSince = null;
    updated.occupiedUntil = null;
  }
  const next = [...rooms];
  next[index] = updated;
  return { rooms: next, known: true };
}
