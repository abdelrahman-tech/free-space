import { CheckInOutcome, checkInWithDevice } from '../core/checkin-flow.js';
import { openDeviceVault, describeThisDevice } from '../core/device-key.js';
import { h, mount } from '../core/dom.js';
import { floorLabel, formatClock, formatCountdown } from '../core/format.js';
import { extractQrToken } from '../core/qr-token.js';
import { hasPermission, Permission } from '../core/session.js';
import { endpoints, startPage } from '../layout.js';
import { button, describeError, linkButton, notice, toast, withBusy } from '../ui.js';

const APPROVAL_POLL_MS = 5_000;
const APPROVAL_POLL_LIMIT = 120; // ten minutes, then ask the person to retry instead of polling forever

const SYMBOLS = { success: 'OK', waiting: '…', problem: '!', busy: '' };

function stateCard({ kind, title, lines = [], extra = null, actions = [] }) {
  return h('section', { class: 'card scan-card', role: kind === 'problem' ? 'alert' : 'status' },
    h('div', { class: 'scan-icon', dataset: { kind }, aria: { hidden: true } }, SYMBOLS[kind]),
    h('h1', null, title),
    lines.map((line) => h('p', { class: 'muted' }, line)),
    extra,
    actions.length ? h('div', { class: 'cluster cluster-center' }, actions) : null);
}

startPage({
  title: 'Check in',
  permission: Permission.checkIn,
  async render({ user, main }) {
    const token = extractQrToken(location.search);
    const canSeeBoard = hasPermission(user, Permission.viewRooms);
    const boardLink = canSeeBoard ? [linkButton({ label: 'See all rooms', href: '/board.html' })] : [];
    let pollTimer = null;
    let countdownTimer = null;
    let pollCount = 0;

    const show = (card) => {
      clearTimeout(pollTimer);
      clearInterval(countdownTimer);
      mount(main, card);
      main.focus();
    };

    if (token === null) {
      show(stateCard({ kind: 'problem', title: 'This is not a room code', lines: ['Scan the QR code on the room door with your phone camera. It opens this page with the room already filled in.'], actions: boardLink }));
      return;
    }
    if (!window.isSecureContext || !globalThis.crypto?.subtle) {
      show(stateCard({ kind: 'problem', title: 'A secure connection is needed', lines: ['Your phone keeps a private key to prove it is you. Browsers only allow that on https:// pages. Ask an administrator to open Free Space over HTTPS.'] }));
      return;
    }

    const vault = await openDeviceVault();
    const label = describeThisDevice(navigator.userAgent);
    const memoryNotice = vault.persistent ? null : notice('warning', 'This browser cannot remember your phone', 'You will need approval again next time. Try a normal (non-private) browser window.');

    function showBusy() {
      show(stateCard({ kind: 'busy', title: 'Checking you in…', lines: ['This takes a moment.'] }));
    }

    function showFailure(error) {
      show(stateCard({
        kind: 'problem', title: 'Could not check you in', lines: [describeError(error)],
        actions: [button({ label: 'Try again', variant: 'primary', onClick: () => run(false) }), ...boardLink],
      }));
    }

    function showWaiting() {
      const giveUp = pollCount >= APPROVAL_POLL_LIMIT;
      show(stateCard({
        kind: 'waiting',
        title: 'Waiting for approval',
        lines: [
          'This phone is registered. An administrator has to approve it once before it can check in.',
          giveUp ? 'Still waiting. Ask an administrator to approve this phone, then tap Check again.' : 'You can leave this page open: it checks automatically and checks you in as soon as it is approved.',
        ],
        extra: memoryNotice,
        actions: giveUp ? [button({ label: 'Check again', variant: 'primary', onClick: () => { pollCount = 0; run(false); } })] : [],
      }));
      if (!giveUp) {
        pollCount += 1;
        pollTimer = setTimeout(() => run(true), APPROVAL_POLL_MS);
      }
    }

    function showCheckedOut(roomCode) {
      show(stateCard({ kind: 'success', title: 'You are checked out', lines: [`${roomCode ?? 'The room'} is free again. Thank you.`], actions: boardLink }));
    }

    function showCheckedIn(occupancy) {
      const endMs = Date.parse(occupancy.expectedEndTime);
      const countdown = h('p', { class: 'countdown', role: 'timer', aria: { live: 'off' } }, formatCountdown(endMs - Date.now()));
      const checkOutButton = button({ label: 'Check out now', variant: 'primary' });
      checkOutButton.addEventListener('click', () => withBusy(checkOutButton, async () => {
        try {
          await endpoints.checkIn.checkOut();
          showCheckedOut(occupancy.roomCode);
        } catch (error) {
          if (!error.isUnauthorized) toast(describeError(error), 'error');
        }
      }));
      show(stateCard({
        kind: 'success',
        title: `You are in ${occupancy.roomCode ?? 'the room'}`,
        lines: [
          [occupancy.building, Number.isInteger(occupancy.floor) ? floorLabel(occupancy.floor) : null].filter(Boolean).join(' · '),
          `Checked in at ${formatClock(occupancy.checkInTime)}. The room is released automatically at ${formatClock(occupancy.expectedEndTime)}.`,
        ].filter(Boolean),
        extra: countdown,
        actions: [checkOutButton, ...boardLink],
      }));
      countdownTimer = setInterval(() => {
        const remaining = endMs - Date.now();
        countdown.textContent = formatCountdown(remaining);
        if (remaining <= 0) {
          show(stateCard({ kind: 'success', title: 'Your time in this room has ended', lines: ['The room was released automatically.'], actions: boardLink }));
        }
      }, 1000);
    }

    function present(result) {
      switch (result.outcome) {
        case CheckInOutcome.CheckedIn:
          pollCount = 0;
          showCheckedIn(result.occupancy);
          break;
        case CheckInOutcome.AwaitingApproval:
          showWaiting();
          break;
        case CheckInOutcome.DeviceRevoked:
          show(stateCard({
            kind: 'problem', title: 'This phone was removed', lines: ['An administrator revoked this phone. You can register it again; it will need a new approval.'],
            actions: [button({ label: 'Register this phone again', variant: 'primary', onClick: async () => { await vault.remove(user.id); pollCount = 0; run(false); } }), ...boardLink],
          }));
          break;
        case CheckInOutcome.RoomOccupied:
          show(stateCard({
            kind: 'problem', title: 'This room is already in use', lines: ['Someone else checked in first. Ask them to check out, or choose another room.'],
            actions: [button({ label: 'Try again', variant: 'primary', onClick: () => run(false) }), ...boardLink],
          }));
          break;
        case CheckInOutcome.RoomNotFound:
          show(stateCard({ kind: 'problem', title: 'This code is no longer valid', lines: ['The QR code on the door was replaced or switched off. Ask an administrator for the current one.'], actions: boardLink }));
          break;
        default:
          show(stateCard({
            kind: 'problem', title: 'Check-in was refused', lines: [describeError(result.error)],
            actions: [button({ label: 'Try again', variant: 'primary', onClick: () => run(false) }), ...boardLink],
          }));
      }
    }

    async function run(quiet) {
      if (!quiet) showBusy();
      try {
        present(await checkInWithDevice({ vault, endpoints, userId: user.id, qrToken: token, label }));
      } catch (error) {
        if (error.isUnauthorized) return;
        if (quiet && pollCount < APPROVAL_POLL_LIMIT) { pollCount += 1; pollTimer = setTimeout(() => run(true), APPROVAL_POLL_MS); return; } // a blip while waiting: keep the waiting screen, but not forever
        showFailure(error);
      }
    }

    await run(false);
  },
});
