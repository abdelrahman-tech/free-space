import { h, mount } from '../core/dom.js';
import { deviceStatusLabel, formatDateTime, shortFingerprint } from '../core/format.js';
import { Permission } from '../core/session.js';
import { endpoints, startPage } from '../layout.js';
import {
  button, confirmDialog, describeError, emptyState, notice, pill, selectField, toast, withBusy,
} from '../ui.js';

const STATUS_PILL = { pending: 'pending', approved: 'available', revoked: 'revoked' };

startPage({
  title: 'Phones',
  permission: Permission.manageDevices,
  async render({ main }) {
    const filter = selectField({
      label: 'Show', name: 'status', value: 'pending',
      options: [{ value: 'pending', label: 'Waiting for approval' }, { value: 'approved', label: 'Approved' }, { value: 'revoked', label: 'Revoked' }, { value: '', label: 'All phones' }],
    });
    const listHost = h('div');
    let ownerNames = new Map();
    let ownerNamesAvailable = true;
    try {
      ownerNames = new Map((await endpoints.users.list('instructor')).map((user) => [user.id, user.fullName]));
    } catch {
      ownerNamesAvailable = false; // MANAGE_USERS is a separate permission; without it only the short owner id can be shown
    }
    const ownerOf = (device) => ownerNames.get(device.instructorId) ?? `Instructor ${device.instructorId.slice(0, 8)}`;

    function actionsFor(device) {
      const actions = [];
      if (device.status === 'pending') {
        const approve = button({ label: 'Approve', small: true, variant: 'primary' });
        approve.addEventListener('click', () => withBusy(approve, async () => {
          try { await endpoints.devices.approve(device.id); toast(`Approved ${device.label ?? 'phone'}.`, 'success'); await load(); } catch (error) { toast(describeError(error), 'error'); }
        }));
        actions.push(approve);
      }
      if (device.status !== 'revoked') {
        const revoke = button({ label: 'Revoke', small: true, variant: 'danger' });
        revoke.addEventListener('click', async () => {
          const confirmed = await confirmDialog({ title: 'Revoke this phone?', message: `${ownerOf(device)} will no longer be able to check in with ${device.label ?? 'this phone'}. This cannot be undone; they would have to register again.`, confirmLabel: 'Revoke phone', danger: true });
          if (!confirmed) return;
          await withBusy(revoke, async () => {
            try { await endpoints.devices.revoke(device.id); toast('Phone revoked.', 'success'); await load(); } catch (error) { toast(describeError(error), 'error'); }
          });
        });
        actions.push(revoke);
      }
      return actions;
    }

    async function load() {
      const devices = await endpoints.devices.list({ status: filter.value || undefined });
      if (devices.length === 0) {
        mount(listHost, emptyState(filter.value === 'pending' ? 'Nothing is waiting' : 'No phones here', filter.value === 'pending' ? 'New phones appear here after an instructor scans a room code for the first time.' : 'Nothing matches this filter.'));
        return;
      }
      const headings = ['Instructor', 'Phone', 'Status', 'Registered', 'Fingerprint', 'Actions'].map((heading) => h('th', { scope: 'col' }, heading === 'Actions' ? h('span', { class: 'visually-hidden' }, heading) : heading));
      mount(listHost, h('div', { class: 'table-wrap' }, h('table', { class: 'table-stack' },
        h('thead', null, h('tr', null, headings)),
        h('tbody', null, devices.map((device) => h('tr', { dataset: { deviceId: device.id } },
          h('td', { dataset: { label: 'Instructor' } }, h('bdi', null, ownerOf(device))),
          h('td', { dataset: { label: 'Phone' } }, h('bdi', null, device.label || 'Unnamed phone')),
          h('td', { dataset: { label: 'Status' } }, pill(STATUS_PILL[device.status] ?? 'neutral', deviceStatusLabel(device.status))),
          h('td', { dataset: { label: 'Registered' } }, formatDateTime(device.enrolledAt)),
          h('td', { class: 'mono', dataset: { label: 'Fingerprint' } }, shortFingerprint(device.keyFingerprint)),
          h('td', { class: 'actions' }, h('div', { class: 'cluster' }, actionsFor(device)))))))));
    }

    filter.control.addEventListener('change', () => load().catch((error) => toast(describeError(error), 'error')));
    mount(main,
      h('div', { class: 'page-head' }, h('div', null, h('h1', null, 'Phones'), h('p', { class: 'muted' }, 'Approve an instructor’s phone once; it can then check them in by signing with its private key.'))),
      ownerNamesAvailable ? null : notice('warning', 'Instructor names are hidden', 'Your account cannot list users, so phones are labelled with a short id instead of a name.'),
      h('div', { class: 'card card-tight' }, h('div', { class: 'form-grid' }, filter.element)),
      listHost);
    await load();
  },
});
