import { h, mount } from '../core/dom.js';
import { floorLabel, roomTypeLabel, statusLabel } from '../core/format.js';
import { sortRooms } from '../core/room-model.js';
import { Permission } from '../core/session.js';
import { validateRoomForm } from '../core/validate.js';
import { endpoints, startPage } from '../layout.js';
import {
  button, checkboxField, confirmDialog, describeError, emptyState, notice, openDialog, openFormDialog, pill, selectField, textField, toast, withBusy, tableHead,
} from '../ui.js';

const DEFAULT_DURATION_MINUTES = 90;

/** Builds the create/edit form. `room` is the full RoomDto when editing, or null when creating. */
function openRoomDialog(room, onSaved) {
  const editing = room !== null;
  const roomType = selectField({
    label: 'Type', name: 'roomType', disabled: editing, value: room?.roomType ?? 'lectureHall',
    options: [{ value: 'lectureHall', label: 'Lecture hall' }, { value: 'lab', label: 'Lab' }],
    hint: editing ? 'The type of an existing room cannot be changed.' : undefined,
  });
  const code = textField({ label: 'Room code', name: 'code', value: room?.code ?? '', required: true, maxLength: 32, hint: 'Shown on the board, for example LH-101.' });
  const building = textField({ label: 'Building', name: 'building', value: room?.building ?? '', required: true, maxLength: 64 });
  const floor = textField({ label: 'Floor', name: 'floor', value: room ? String(room.floor) : '0', required: true, maxLength: 4, hint: '0 is the ground floor, -1 the first basement.' });
  const capacity = textField({ label: 'Seats', name: 'capacity', value: room ? String(room.capacity) : '', required: true, inputMode: 'numeric', maxLength: 4 });
  const duration = textField({ label: 'Default booking (minutes)', name: 'defaultDurationMinutes', value: String(room?.defaultDurationMinutes ?? DEFAULT_DURATION_MINUTES), required: true, inputMode: 'numeric', maxLength: 3, hint: 'How long a check-in lasts before the room is released automatically.' });
  const amphitheater = checkboxField({ label: 'Amphitheatre seating', name: 'isAmphitheater', checked: Boolean(room?.isAmphitheater) });
  const labType = textField({ label: 'Lab type', name: 'labType', value: room?.labType ?? '', maxLength: 64, hint: 'Optional, for example Networks or Chemistry.' });

  const syncTypeFields = () => {
    const isLab = roomType.value === 'lab';
    amphitheater.element.hidden = isLab;
    labType.element.hidden = !isLab;
  };
  roomType.control.addEventListener('change', syncTypeFields);
  syncTypeFields();

  return openFormDialog({
    title: editing ? `Edit ${room.code}` : 'New room',
    fields: { roomType, code, building, floor, capacity, defaultDurationMinutes: duration, isAmphitheater: amphitheater, labType },
    validate: () => validateRoomForm({
      code: code.value, building: building.value, floor: floor.value, capacity: capacity.value, defaultDurationMinutes: duration.value, roomType: roomType.value, labType: labType.value,
    }),
    async submit() {
      const isLab = roomType.value === 'lab';
      const payload = {
        roomType: roomType.value, code: code.value.trim(), building: building.value.trim(), floor: Number(floor.value.trim()), capacity: Number(capacity.value.trim()),
        defaultDurationMinutes: Number(duration.value.trim()), isAmphitheater: !isLab && amphitheater.checked, labType: isLab ? labType.value.trim() || null : null,
      };
      if (editing) await endpoints.rooms.update(room.id, payload);
      else await endpoints.rooms.create(payload);
      toast(editing ? 'Room saved.' : 'Room created.', 'success');
    },
    onClose: (returnValue) => { if (returnValue === 'saved') onSaved(); },
  });
}

async function printQr(room, imageUrl) {
  const image = h('img', { src: imageUrl, alt: `QR code for ${room.code}` });
  const sheet = h('div', { class: 'print-sheet' },
    h('h1', null, room.code),
    h('p', null, [room.building, floorLabel(room.floor)].join(' · ')),
    image,
    h('p', null, 'Scan with your phone camera to check in to this room.'));
  document.body.append(sheet);
  try { await image.decode(); } catch { /* print anyway; the browser shows what it has */ }
  const cleanup = () => { sheet.remove(); window.removeEventListener('afterprint', cleanup); };
  window.addEventListener('afterprint', cleanup);
  window.print();
}

async function openQrDialog(roomSummary) {
  const body = h('div', { class: 'stack' });
  const handle = openDialog({ title: `QR code for ${roomSummary.code}`, content: body });

  async function show() {
    const room = await endpoints.rooms.get(roomSummary.id);
    const qr = room.qrCode;
    const close = button({ label: 'Close', onClick: () => handle.close('close') });
    if (!qr || !qr.isActive) {
      const generate = button({ label: 'Generate a code', variant: 'primary' });
      generate.addEventListener('click', () => withBusy(generate, async () => {
        try { await endpoints.rooms.regenerateQr(room.id); await show(); } catch (error) { toast(describeError(error), 'error'); }
      }));
      mount(body, notice('warning', 'This room has no active QR code', 'Nobody can check in here until a code is generated.'), h('div', { class: 'form-actions' }, close, generate));
      return;
    }
    const imageUrl = endpoints.rooms.qrImageUrl(room.id, qr.generatedAt);
    const regenerate = button({ label: 'Replace code', variant: 'secondary' });
    const deactivate = button({ label: 'Switch off', variant: 'danger' });
    regenerate.addEventListener('click', async () => {
      const confirmed = await confirmDialog({ title: 'Replace this QR code?', message: 'The code printed on the door stops working immediately. You will need to print and put up the new one.', confirmLabel: 'Replace code', danger: true });
      if (!confirmed) return;
      await withBusy(regenerate, async () => {
        try { await endpoints.rooms.regenerateQr(room.id); toast('New QR code generated.', 'success'); await show(); } catch (error) { toast(describeError(error), 'error'); }
      });
    });
    deactivate.addEventListener('click', async () => {
      const confirmed = await confirmDialog({ title: 'Switch off this QR code?', message: 'Nobody can check in to this room until you generate a new code.', confirmLabel: 'Switch off', danger: true });
      if (!confirmed) return;
      await withBusy(deactivate, async () => {
        try { await endpoints.rooms.deactivateQr(room.id); toast('QR code switched off.', 'success'); await show(); } catch (error) { toast(describeError(error), 'error'); }
      });
    });
    mount(body,
      h('div', { class: 'qr-frame' }, h('img', { src: imageUrl, alt: `QR code that checks in to ${room.code}`, width: 320, height: 320 })),
      h('p', { class: 'muted small center-text mono', dir: 'ltr' }, qr.payload),
      h('div', { class: 'cluster cluster-center' },
        button({ label: 'Print', variant: 'primary', onClick: () => printQr(room, imageUrl) }), regenerate, deactivate, close));
  }

  try {
    await show();
  } catch (error) {
    mount(body, notice('error', 'Could not load the QR code', describeError(error)));
  }
}

function roomRow(room, reload) {
  const editButton = button({ label: 'Edit', small: true });
  editButton.addEventListener('click', () => withBusy(editButton, async () => {
    try { openRoomDialog(await endpoints.rooms.get(room.id), reload); } catch (error) { toast(describeError(error), 'error'); }
  }));
  const deleteButton = button({ label: 'Delete', small: true, variant: 'danger' });
  deleteButton.addEventListener('click', async () => {
    const confirmed = await confirmDialog({
      title: `Delete ${room.code}?`, message: 'The room, its QR code and its timetable are removed. Past usage stays in reports.', confirmLabel: 'Delete room', danger: true,
    });
    if (!confirmed) return;
    await withBusy(deleteButton, async () => {
      try { await endpoints.rooms.remove(room.id); toast('Room deleted.', 'success'); await reload(); } catch (error) { toast(describeError(error), 'error'); }
    });
  });
  return h('tr', { dataset: { roomId: room.id } },
    h('td', { class: 'nobreak', dataset: { label: 'Room' } }, h('strong', null, room.code)),
    h('td', { dataset: { label: 'Building' } }, room.building),
    h('td', { dataset: { label: 'Floor' } }, floorLabel(room.floor)),
    h('td', { class: 'num', dataset: { label: 'Seats' } }, room.capacity),
    h('td', { dataset: { label: 'Type' } }, roomTypeLabel(room.roomType)),
    h('td', { dataset: { label: 'Status' } }, pill(room.status === 'occupied' ? 'occupied' : 'available', statusLabel(room.status))),
    h('td', { class: 'actions' }, h('div', { class: 'cluster' }, button({ label: 'QR code', small: true, onClick: () => openQrDialog(room) }), editButton, deleteButton)));
}

startPage({
  title: 'Manage rooms',
  permission: Permission.manageRooms,
  async render({ main }) {
    const tableHost = h('div');

    async function load() {
      const rooms = sortRooms(await endpoints.rooms.list());
      if (rooms.length === 0) {
        mount(tableHost, emptyState('No rooms yet', 'Add the first lecture hall or lab.', button({ label: 'New room', variant: 'primary', onClick: () => openRoomDialog(null, load) })));
        return;
      }
      mount(tableHost, h('div', { class: 'table-wrap' }, h('table', { class: 'table-stack' },
        tableHead(['Room', 'Building', 'Floor', 'Seats', 'Type', 'Status', 'Actions'], { numeric: ['Seats'], hidden: ['Actions'] }),
        h('tbody', null, rooms.map((room) => roomRow(room, load))))));
    }

    mount(main,
      h('div', { class: 'page-head' },
        h('div', null, h('h1', null, 'Manage rooms'), h('p', { class: 'muted' }, 'Add rooms, print their door QR codes, and keep the list up to date.')),
        button({ label: 'New room', variant: 'primary', onClick: () => openRoomDialog(null, load) })),
      tableHost);
    await load();
  },
});
