import {
  floorLabel, formatClock, formatEndsIn, occupantLabel, roomTypeLabel, statusLabel,
} from '../core/format.js';
import { h, mount } from '../core/dom.js';
import {
  applyRoomEvent, filterRooms, listBuildings, sortRooms, summarizeRooms,
} from '../core/room-model.js';
import { Permission } from '../core/session.js';
import { endpoints, startPage } from '../layout.js';
import { describeError, emptyState, notice, pill, selectField, textField } from '../ui.js';

const REFRESH_DEBOUNCE_MS = 250;
const SAFETY_POLL_MS = 60_000;
const TICK_MS = 30_000;
const RECONNECT_MS = 5_000;

/** "since 14:00 · until 15:30 · ends in 1 h 30 min", each piece kept whole so a unit never wraps away from its number. */
function occupiedLine(room, nowMs) {
  const parts = [];
  if (room.occupiedSince) parts.push(`since ${formatClock(room.occupiedSince)}`);
  if (room.occupiedUntil) parts.push(`until ${formatClock(room.occupiedUntil)}`);
  const endsIn = formatEndsIn(room.occupiedUntil, nowMs);
  if (endsIn) parts.push(endsIn);
  return parts.flatMap((part, index) => [index > 0 ? ' · ' : '', h('span', { class: 'nobreak' }, part)]);
}

function roomCard(room, nowMs, isFlashing) {
  const occupied = room.status === 'occupied';
  const occupant = occupantLabel(room.occupiedByName, room.occupiedByTitle);
  return h('article', { class: ['card', 'room-card', isFlashing && 'is-flashing'], dataset: { status: room.status, roomId: room.id } },
    h('div', { class: 'room-card-head' },
      h('h3', { class: 'room-code' }, room.code),
      pill(occupied ? 'occupied' : 'available', statusLabel(room.status))),
    h('p', { class: 'room-meta' },
      h('span', null, floorLabel(room.floor)),
      h('span', null, `${room.capacity} seats`),
      h('span', null, roomTypeLabel(room.roomType))),
    h('div', { class: 'room-occupant' },
      occupied
        ? [h('span', { class: 'who' }, h('bdi', null, occupant || 'In use')), h('span', { class: 'muted small' }, occupiedLine(room, nowMs))]
        : h('span', { class: 'muted' }, 'Free right now')));
}

function summaryTile(kind, label, number) {
  return h('div', { class: 'card summary-tile', dataset: { kind } },
    h('span', { class: 'summary-number', dataset: { role: `${kind}-count` } }, number),
    h('span', { class: 'summary-label' }, label));
}

startPage({
  title: 'Rooms',
  permission: Permission.viewRooms,
  async render({ main }) {
    let rooms = [];
    let loaded = false;
    let loadError = null;
    let loadSequence = 0;
    let refreshTimer = null;
    const flashing = new Set();
    const criteria = { text: '', status: '', type: '', building: '' };

    const liveBadge = h('span', { class: 'live-badge', role: 'status', dataset: { state: 'connecting' } }, 'Connecting…');
    const summary = h('div', { class: 'summary-grid', aria: { label: 'Totals' } });
    const results = h('div', { class: 'stack-large', id: 'results', aria: { live: 'polite' } });

    const search = textField({ label: 'Search', name: 'search', placeholder: 'Room, building or person', maxLength: 64 });
    const statusFilter = selectField({ label: 'Status', name: 'status', options: [{ value: '', label: 'All rooms' }, { value: 'available', label: 'Available' }, { value: 'occupied', label: 'Occupied' }] });
    const typeFilter = selectField({ label: 'Type', name: 'type', options: [{ value: '', label: 'All types' }, { value: 'lectureHall', label: 'Lecture halls' }, { value: 'lab', label: 'Labs' }] });
    const buildingFilter = selectField({ label: 'Building', name: 'building', options: [{ value: '', label: 'All buildings' }] });

    search.control.setAttribute('type', 'search');
    search.control.addEventListener('input', () => { criteria.text = search.value; render(); });
    statusFilter.control.addEventListener('change', () => { criteria.status = statusFilter.value; render(); });
    typeFilter.control.addEventListener('change', () => { criteria.type = typeFilter.value; render(); });
    buildingFilter.control.addEventListener('change', () => { criteria.building = buildingFilter.value; render(); });

    function setConnection(state) {
      const text = { live: 'Live', connecting: 'Connecting…', reconnecting: 'Reconnecting…', offline: 'Offline – refreshing every minute' }[state];
      liveBadge.dataset.state = state;
      liveBadge.textContent = text;
    }

    function syncBuildingOptions() {
      const buildings = listBuildings(rooms);
      if (criteria.building && !buildings.includes(criteria.building)) { criteria.building = ''; }
      const options = [h('option', { value: '' }, 'All buildings'), ...buildings.map((building) => h('option', { value: building, selected: building === criteria.building }, building))];
      mount(buildingFilter.control, ...options);
      buildingFilter.control.value = criteria.building;
    }

    function render() {
      const totals = summarizeRooms(rooms);
      mount(summary,
        summaryTile('available', 'Available', totals.available),
        summaryTile('occupied', 'Occupied', totals.occupied),
        summaryTile('total', 'Total rooms', totals.total));

      if (loadError && !loaded) {
        mount(results, notice('error', 'Could not load the rooms', loadError));
        return;
      }
      if (!loaded) { mount(results, notice(null, null, 'Loading rooms…')); return; }
      if (rooms.length === 0) { mount(results, emptyState('No rooms yet', 'An administrator needs to add rooms before they appear here.')); return; }

      const visible = sortRooms(filterRooms(rooms, criteria));
      if (visible.length === 0) { mount(results, emptyState('No rooms match', 'Try a different search or clear the filters.')); return; }

      const nowMs = Date.now();
      const byBuilding = new Map();
      for (const room of visible) {
        if (!byBuilding.has(room.building)) byBuilding.set(room.building, []);
        byBuilding.get(room.building).push(room);
      }
      mount(results, loadError ? notice('warning', 'Showing the last known state', loadError) : null,
        [...byBuilding.entries()].map(([building, buildingRooms]) => h('section', { class: 'building-section', aria: { label: building } },
          h('div', { class: 'building-title' }, h('h2', null, building), h('span', { class: 'muted' }, `${buildingRooms.length} ${buildingRooms.length === 1 ? 'room' : 'rooms'}`)),
          h('div', { class: 'room-grid' }, buildingRooms.map((room) => roomCard(room, nowMs, flashing.has(room.id)))))));
      flashing.clear();
    }

    async function refresh() {
      loadSequence += 1;
      const sequence = loadSequence;
      try {
        const fresh = await endpoints.rooms.list();
        if (sequence !== loadSequence) return;
        if (loaded) {
          const before = new Map(rooms.map((room) => [room.id, room.status]));
          for (const room of fresh) if (before.has(room.id) && before.get(room.id) !== room.status) flashing.add(room.id);
        }
        rooms = fresh;
        loaded = true;
        loadError = null;
        syncBuildingOptions();
      } catch (error) {
        if (error.isUnauthorized || sequence !== loadSequence) return;
        loadError = describeError(error);
      }
      render();
    }

    function scheduleRefresh(delayMs = REFRESH_DEBOUNCE_MS) {
      clearTimeout(refreshTimer);
      refreshTimer = setTimeout(refresh, delayMs);
    }

    let source = null;
    function connect() {
      if (typeof EventSource === 'undefined') { setConnection('offline'); return; }
      source = new EventSource('/api/stream/rooms');
      source.addEventListener('ready', () => { setConnection('live'); scheduleRefresh(0); });
      source.addEventListener('room', (message) => {
        let event;
        try { event = JSON.parse(message.data); } catch { return; }
        const update = applyRoomEvent(rooms, event);
        if (update.known) { rooms = update.rooms; flashing.add(event.roomId); render(); }
        scheduleRefresh(update.known ? REFRESH_DEBOUNCE_MS : 0);
      });
      source.addEventListener('error', () => {
        if (source.readyState === EventSource.CLOSED) {
          // A closed stream means the server refused it (sign-in lost, or too many open streams): check the session, then try again.
          setConnection('offline');
          endpoints.auth.me().catch(() => {});
          source = null;
          setTimeout(connect, RECONNECT_MS);
        } else {
          setConnection('reconnecting');
        }
      });
    }

    mount(main,
      h('div', { class: 'page-head' },
        h('div', null, h('h1', null, 'Rooms'), h('p', { class: 'muted' }, 'Free or in use, updated the moment someone checks in or out.')),
        liveBadge),
      summary,
      h('div', { class: 'card card-tight filter-bar' }, search.element, statusFilter.element, typeFilter.element, buildingFilter.element),
      results);
    render();
    await refresh();
    connect();

    setInterval(() => { if (loaded) render(); }, TICK_MS); // keeps "ends in N min" honest between events
    setInterval(() => { if (!document.hidden) refresh(); }, SAFETY_POLL_MS);
    document.addEventListener('visibilitychange', () => { if (!document.hidden) scheduleRefresh(0); });
    window.addEventListener('pagehide', () => source?.close());
  },
});
