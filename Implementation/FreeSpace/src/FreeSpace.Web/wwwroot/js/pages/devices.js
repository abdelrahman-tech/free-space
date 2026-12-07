import { openDeviceVault, describeThisDevice } from '../core/device-key.js';
import { prepareDevice, CheckInOutcome } from '../core/checkin-flow.js';
import { h, mount } from '../core/dom.js';
import { deviceStatusLabel, floorLabel, formatClock, formatDateTime, shortFingerprint } from '../core/format.js';
import { Permission } from '../core/session.js';
import { endpoints, startPage } from '../layout.js';
import { button, describeError, emptyState, notice, pill, toast, withBusy } from '../ui.js';

const STATUS_PILL = { pending: 'pending', approved: 'available', revoked: 'revoked' };

startPage({
  title: 'My phones',
  permission: Permission.checkIn,
  async render({ user, main }) {
    const vault = await openDeviceVault();
    const label = describeThisDevice(navigator.userAgent);
    const thisPhone = h('div', { class: 'card stack' });
    const currentRoom = h('div', { class: 'card stack' });
    const phoneList = h('div', { class: 'card' });

    async function renderThisPhone(devices) {
      const record = await vault.load(user.id);
      const known = record?.deviceId ? devices.find((device) => device.id.toLowerCase() === record.deviceId) : null;
      const secureContext = window.isSecureContext && Boolean(globalThis.crypto?.subtle);
      const registerButton = button({ label: known ? 'Check status' : 'Register this phone', variant: known ? 'secondary' : 'primary', disabled: !secureContext });
      registerButton.addEventListener('click', () => withBusy(registerButton, async () => {
        try {
          const result = await prepareDevice({ vault, endpoints, userId: user.id, label });
          toast(result.outcome === CheckInOutcome.Ready ? 'This phone is approved and ready.' : result.outcome === CheckInOutcome.DeviceRevoked ? 'This phone was revoked by an administrator.' : 'Registered. An administrator has to approve this phone.', 'success');
          await load();
        } catch (error) {
          if (!error.isUnauthorized) toast(describeError(error), 'error');
        }
      }));
      mount(thisPhone,
        h('div', { class: 'card-header' }, h('h2', null, 'This phone'), known ? pill(STATUS_PILL[known.status] ?? 'neutral', deviceStatusLabel(known.status)) : pill('neutral', 'Not registered')),
        h('p', { class: 'muted' }, known
          ? (known.status === 'approved' ? 'Scan a room QR code with this phone to check in.' : known.status === 'pending' ? 'Waiting for an administrator to approve this phone. Scanning a room code now will check you in automatically once it is approved.' : 'An administrator removed this phone. Register it again to request a new approval.')
          : 'Register this phone once. After an administrator approves it, scanning a room QR code checks you in.'),
        secureContext ? null : notice('warning', 'Secure connection needed', 'This page must be opened over HTTPS before the phone can be registered.'),
        vault.persistent ? null : notice('warning', 'This browser cannot remember your phone', 'Use a normal (non-private) browser window.'),
        h('div', { class: 'cluster' }, known && known.status === 'revoked'
          ? button({ label: 'Register again', variant: 'primary', onClick: async (event) => { await withBusy(event.currentTarget, async () => { await vault.remove(user.id); try { await prepareDevice({ vault, endpoints, userId: user.id, label }); await load(); } catch (error) { if (!error.isUnauthorized) toast(describeError(error), 'error'); } }); } })
          : registerButton));
      return known;
    }

    function renderCurrentRoom(current) {
      const session = current?.session;
      const checkOutButton = button({ label: 'Check out now', variant: 'primary' });
      checkOutButton.addEventListener('click', () => withBusy(checkOutButton, async () => {
        try {
          await endpoints.checkIn.checkOut();
          toast('You are checked out.', 'success');
          await load();
        } catch (error) {
          if (!error.isUnauthorized) toast(describeError(error), 'error');
        }
      }));
      mount(currentRoom,
        h('div', { class: 'card-header' }, h('h2', null, 'Your room right now'), session ? pill('occupied', 'Checked in') : pill('neutral', 'Not checked in')),
        session
          ? [h('p', null, h('strong', null, session.roomCode ?? 'A room'), ' ', [session.building, Number.isInteger(session.floor) ? floorLabel(session.floor) : null].filter(Boolean).join(' · ')),
            h('p', { class: 'muted' }, `Since ${formatClock(session.checkInTime)}. Released automatically at ${formatClock(session.expectedEndTime)}.`),
            h('div', { class: 'cluster' }, checkOutButton)]
          : h('p', { class: 'muted' }, 'Scan the QR code on a room door to check in.'));
    }

    function renderList(devices) {
      if (devices.length === 0) { mount(phoneList, emptyState('No phones yet', 'Register this phone above to get started.')); return; }
      mount(phoneList,
        h('div', { class: 'card-header' }, h('h2', null, 'All my phones')),
        h('div', { class: 'table-wrap' }, h('table', { class: 'table-stack' },
          h('thead', null, h('tr', null, ['Phone', 'Status', 'Registered', 'Approved', 'Key fingerprint'].map((heading) => h('th', { scope: 'col' }, heading)))),
          h('tbody', null, devices.map((device) => h('tr', null,
            h('td', { dataset: { label: 'Phone' } }, h('bdi', null, device.label || 'Unnamed phone')),
            h('td', { dataset: { label: 'Status' } }, pill(STATUS_PILL[device.status] ?? 'neutral', deviceStatusLabel(device.status))),
            h('td', { dataset: { label: 'Registered' } }, formatDateTime(device.enrolledAt)),
            h('td', { dataset: { label: 'Approved' } }, device.approvedAt ? formatDateTime(device.approvedAt) : '–'),
            h('td', { class: 'mono', dataset: { label: 'Key fingerprint' } }, shortFingerprint(device.keyFingerprint))))))));
    }

    async function load() {
      const [devices, current] = await Promise.all([endpoints.devices.mine(), endpoints.checkIn.current()]);
      await renderThisPhone(devices);
      renderCurrentRoom(current);
      renderList(devices);
    }

    mount(main,
      h('div', { class: 'page-head' }, h('div', null, h('h1', null, 'My phones'), h('p', { class: 'muted' }, 'A phone must be approved once before it can check you in.'))),
      thisPhone, currentRoom, phoneList);
    await load();
  },
});
