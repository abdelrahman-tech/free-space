import { h, mount } from '../core/dom.js';
import { DAY_ORDER, dayLabel, formatDate } from '../core/format.js';
import { sortRooms } from '../core/room-model.js';
import { findOverlap, groupSlotsByDay, slotTimeRange } from '../core/schedule-model.js';
import { isoDateLocal, shiftIsoDate } from '../core/report-model.js';
import { Permission } from '../core/session.js';
import { validateScheduleForm } from '../core/validate.js';
import { endpoints, startPage } from '../layout.js';
import {
  button, confirmDialog, describeError, emptyState, formBanner, linkButton, selectField, showClientErrors, showServerError, textField, toast, withBusy,
} from '../ui.js';

const DEFAULT_TERM_DAYS = 120;

startPage({
  title: 'Timetable',
  permission: Permission.manageRooms,
  async render({ main }) {
    const rooms = sortRooms(await endpoints.rooms.list());
    if (rooms.length === 0) {
      mount(main, h('div', { class: 'page-head' }, h('h1', null, 'Timetable')),
        emptyState('Add a room first', 'The timetable lists when each room is scheduled for teaching.', linkButton({ label: 'Manage rooms', href: '/admin/rooms.html', variant: 'primary' })));
      return;
    }
    const roomCodeById = new Map(rooms.map((room) => [room.id, room.code]));
    const roomOptions = rooms.map((room) => ({ value: room.id, label: `${room.code} · ${room.building}` }));
    const today = isoDateLocal();

    // ---- add form ----
    const room = selectField({ label: 'Room', name: 'roomId', options: roomOptions });
    const day = selectField({ label: 'Day', name: 'dayOfWeek', options: DAY_ORDER.map((value) => ({ value, label: dayLabel(value) })) });
    const startTime = textField({ label: 'Starts', name: 'startTime', type: 'time', value: '09:00', required: true });
    const endTime = textField({ label: 'Ends', name: 'endTime', type: 'time', value: '10:30', required: true });
    const courseCode = textField({ label: 'Course (optional)', name: 'courseCode', maxLength: 32, placeholder: 'e.g. CS101' });
    const effectiveFrom = textField({ label: 'From date', name: 'effectiveFrom', type: 'date', value: today, required: true });
    const effectiveTo = textField({ label: 'Until date', name: 'effectiveTo', type: 'date', value: shiftIsoDate(today, DEFAULT_TERM_DAYS), required: true, hint: 'The last day this weekly slot applies.' });
    const banner = formBanner();
    const addButton = h('button', { type: 'submit', class: 'btn btn-primary' }, 'Add to timetable');
    const fields = { roomId: room, dayOfWeek: day, startTime, endTime, courseCode, effectiveFrom, effectiveTo };

    // ---- list ----
    const filter = selectField({ label: 'Show', name: 'filter', options: [{ value: '', label: 'All rooms' }, ...roomOptions] });
    const listHost = h('div', { class: 'stack-large' });

    async function loadSlots(roomId) {
      return endpoints.schedule.list(roomId || undefined);
    }

    async function renderList() {
      const slots = await loadSlots(filter.value);
      if (slots.length === 0) { mount(listHost, emptyState('Nothing scheduled', 'Add the first slot above.')); return slots; }
      mount(listHost, groupSlotsByDay(slots, roomCodeById).map((group) => h('section', { class: 'card stack', aria: { label: dayLabel(group.day) }, dataset: { day: group.day } },
        h('h2', null, dayLabel(group.day)),
        h('div', { class: 'table-wrap' }, h('table', { class: 'table-stack' },
          h('thead', null, h('tr', null, ['Time', 'Room', 'Course', 'Applies', 'Actions'].map((heading) => h('th', { scope: 'col' }, heading === 'Actions' ? h('span', { class: 'visually-hidden' }, heading) : heading)))),
          h('tbody', null, group.slots.map((slot) => {
            const remove = button({ label: 'Delete', small: true, variant: 'danger' });
            remove.addEventListener('click', async () => {
              const confirmed = await confirmDialog({ title: 'Delete this slot?', message: `${dayLabel(slot.dayOfWeek)} ${slotTimeRange(slot)} in ${roomCodeById.get(slot.roomId) ?? 'a removed room'}.`, confirmLabel: 'Delete slot', danger: true });
              if (!confirmed) return;
              await withBusy(remove, async () => {
                try { await endpoints.schedule.remove(slot.id); toast('Slot deleted.', 'success'); await renderList(); } catch (error) { toast(describeError(error), 'error'); }
              });
            });
            return h('tr', { dataset: { slotId: slot.id } },
              h('td', { class: 'mono nobreak', dataset: { label: 'Time' } }, slotTimeRange(slot)),
              h('td', { class: 'nobreak', dataset: { label: 'Room' } }, roomCodeById.get(slot.roomId) ?? 'Removed room'),
              h('td', { dataset: { label: 'Course' } }, h('bdi', null, slot.courseCode ?? '–')),
              h('td', { dataset: { label: 'Applies' } }, h('span', { class: 'nobreak' }, formatDate(slot.effectiveFrom)), ' to ', h('span', { class: 'nobreak' }, formatDate(slot.effectiveTo))),
              h('td', { class: 'actions' }, remove));
          })))))));
      return slots;
    }

    async function onSubmit(event) {
      event.preventDefault();
      banner.hide();
      const values = {
        roomId: room.value, dayOfWeek: day.value, startTime: startTime.value, endTime: endTime.value, courseCode: courseCode.value,
        effectiveFrom: effectiveFrom.value, effectiveTo: effectiveTo.value,
      };
      if (!showClientErrors(validateScheduleForm(values), fields)) return;
      await withBusy(addButton, async () => {
        try {
          const candidate = { ...values, id: null, courseCode: values.courseCode.trim() || null };
          const clash = findOverlap(candidate, await loadSlots(values.roomId));
          if (clash) {
            startTime.setError(`This overlaps ${clash.courseCode ?? 'another slot'} on ${dayLabel(clash.dayOfWeek)} ${slotTimeRange(clash)}.`);
            startTime.focus();
            return;
          }
          await endpoints.schedule.create({ ...candidate, id: undefined });
          toast('Added to the timetable.', 'success');
          courseCode.value = '';
          await renderList();
        } catch (error) {
          if (!error.isUnauthorized) showServerError(error, fields, banner);
        }
      });
    }

    filter.control.addEventListener('change', () => renderList().catch((error) => toast(describeError(error), 'error')));

    mount(main,
      h('div', { class: 'page-head' }, h('div', null, h('h1', null, 'Timetable'), h('p', { class: 'muted' }, 'Weekly teaching slots. Reports compare them with actual room use.'))),
      h('section', { class: 'card stack', aria: { label: 'Add a slot' } },
        h('h2', null, 'Add a slot'),
        h('form', { class: 'stack', novalidate: true, on: { submit: onSubmit } },
          banner.element,
          h('div', { class: 'form-grid' }, room.element, day.element, startTime.element, endTime.element, courseCode.element, effectiveFrom.element, effectiveTo.element),
          h('div', { class: 'form-actions' }, addButton))),
      h('div', { class: 'card card-tight' }, h('div', { class: 'form-grid' }, filter.element)),
      listHost);
    await renderList();
  },
});
