// The complete instructor journey in real browsers, against the real server and PostgreSQL:
// create a room and a user as an administrator, enrol a phone, approve it, check in with a signature the server verifies,
// watch the live board change, and check out.

import assert from 'node:assert/strict';
import { after, before, describe, it } from 'node:test';
import { ADMIN, ApiSession, devices, launchBrowser, startServer } from './support/harness.js';

const INSTRUCTOR = { username: 'dr.hana', password: 'Hana-Password-1', fullName: 'Hana Youssef' };
const SECOND_INSTRUCTOR = { username: 'ta.omar', password: 'Omar-Password-1', fullName: 'Omar Said' };

let server; let browser; let adminContext; let adminPage; let phoneContext; let phone; let scanUrl;

const signInThroughPage = async (page, { username, password }) => {
  await page.getByLabel('Username').fill(username);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
};

const roomCard = (page, code) => page.locator('article.room-card', { hasText: code });

before(async () => {
  server = await startServer();
  browser = await launchBrowser();
  adminContext = await browser.newContext({ viewport: { width: 1280, height: 800 } });
  adminPage = await adminContext.newPage();
  adminPage.setDefaultTimeout(15_000);
  phoneContext = await browser.newContext({ ...devices['Pixel 7'] });
  phone = await phoneContext.newPage();
  phone.setDefaultTimeout(20_000);
});

after(async () => {
  await browser?.close();
  await server?.stop();
});

describe('journey: administrator sets things up in the browser', () => {
  it('signs in and creates a room through the form', async () => {
    await adminPage.goto(`${server.baseUrl}/admin/rooms.html`);
    await adminPage.waitForURL('**/index.html?next=*'); // not signed in yet: the guard sends us to the sign-in page
    assert.match(adminPage.url(), /next=%2Fadmin%2Frooms\.html/);
    await signInThroughPage(adminPage, ADMIN);
    await adminPage.waitForURL('**/admin/rooms.html'); // and back to where we were going

    await adminPage.getByRole('button', { name: 'New room' }).first().click();
    const dialog = adminPage.getByRole('dialog');
    await dialog.getByLabel('Room code').fill('LH-101');
    await dialog.getByLabel('Building').fill('Science');
    await dialog.getByLabel('Floor').fill('1');
    await dialog.getByLabel('Seats').fill('120');
    await dialog.getByRole('button', { name: 'Save' }).click();
    await adminPage.locator('tr', { hasText: 'LH-101' }).waitFor();
    assert.equal(await adminPage.getByRole('dialog').count(), 0);
  });

  it('shows the room form errors next to the fields and keeps the dialog open', async () => {
    await adminPage.getByRole('button', { name: 'New room' }).first().click();
    const dialog = adminPage.getByRole('dialog');
    await dialog.getByLabel('Room code').fill('-bad');
    await dialog.getByLabel('Seats').fill('1e1');
    await dialog.getByRole('button', { name: 'Save' }).click();
    assert.match(await dialog.locator('.field-error').filter({ hasText: /Room code/ }).innerText(), /must start with a letter or digit/);
    assert.match(await dialog.locator('.field-error').filter({ hasText: /Seats/ }).innerText(), /whole number/);
    assert.equal(await dialog.getByLabel('Room code').getAttribute('aria-invalid'), 'true');
    await dialog.getByRole('button', { name: 'Cancel' }).click();
  });

  it('rejects a duplicate room code with the server message', async () => {
    await adminPage.getByRole('button', { name: 'New room' }).first().click();
    const dialog = adminPage.getByRole('dialog');
    await dialog.getByLabel('Room code').fill('LH-101');
    await dialog.getByLabel('Building').fill('Science');
    await dialog.getByLabel('Seats').fill('50');
    await dialog.getByRole('button', { name: 'Save' }).click();
    await dialog.getByRole('alert').filter({ hasText: /already exists/ }).waitFor();
    await dialog.getByRole('button', { name: 'Cancel' }).click();
  });

  it('shows the door QR code as a real image and exposes the scan URL', async () => {
    await adminPage.locator('tr', { hasText: 'LH-101' }).getByRole('button', { name: 'QR code' }).click();
    const dialog = adminPage.getByRole('dialog');
    const image = dialog.locator('.qr-frame img');
    await image.waitFor();
    await adminPage.waitForFunction(() => { const img = document.querySelector('dialog .qr-frame img'); return img && img.complete && img.naturalWidth > 0; });
    scanUrl = (await dialog.locator('p.mono').innerText()).trim();
    assert.ok(scanUrl.startsWith(`${server.baseUrl}/scan.html?t=`), scanUrl);
    await dialog.getByRole('button', { name: 'Close' }).click();
  });

  it('creates an instructor account through the form', async () => {
    await adminPage.goto(`${server.baseUrl}/admin/users.html`);
    await adminPage.getByRole('button', { name: 'New user' }).click();
    const dialog = adminPage.getByRole('dialog');
    await dialog.getByLabel('Full name').fill(INSTRUCTOR.fullName);
    await dialog.getByLabel('Username').fill(INSTRUCTOR.username);
    await dialog.getByLabel('First password').fill(INSTRUCTOR.password);
    await dialog.getByLabel('Employee ID').fill('E-1001');
    await dialog.getByLabel('Title').selectOption('doctor');
    await dialog.getByRole('button', { name: 'Create user' }).click();
    await adminPage.locator('tr', { hasText: INSTRUCTOR.username }).waitFor();
  });
});

describe('journey: the phone', () => {
  it('sends a signed-out visitor from the QR link to sign in, then straight back to the scan', async () => {
    await phone.goto(scanUrl);
    await phone.waitForURL('**/index.html?next=*');
    await signInThroughPage(phone, INSTRUCTOR);
    await phone.waitForURL('**/scan.html?t=*');
    await phone.getByRole('heading', { name: 'Waiting for approval' }).waitFor();
  });

  it('registered exactly one pending phone, labelled from the browser', async () => {
    const admin = await server.admin();
    const registered = await admin.get('/api/devices');
    assert.equal(registered.length, 1);
    assert.equal(registered[0].status, 'pending');
    assert.equal(registered[0].label, 'Chrome on Android');
    assert.equal(registered[0].keyAlgorithm.length > 0, true);
  });

  it('reloading while pending does not register a second phone (the key survived in IndexedDB)', async () => {
    await phone.reload();
    await phone.getByRole('heading', { name: 'Waiting for approval' }).waitFor();
    assert.equal((await (await server.admin()).get('/api/devices')).length, 1);
  });
});

describe('journey: approval, check-in, live board, check-out', () => {
  let board;

  before(async () => {
    board = await adminContext.newPage();
    board.setDefaultTimeout(15_000);
    await board.goto(`${server.baseUrl}/board.html`);
    await roomCard(board, 'LH-101').waitFor();
  });

  it('shows the room as available on the live board, with the stream connected', async () => {
    assert.equal(await roomCard(board, 'LH-101').getAttribute('data-status'), 'available');
    await board.locator('.live-badge[data-state="live"]').waitFor();
    assert.equal(await board.locator('[data-role="available-count"]').innerText(), '1');
  });

  it('lets the administrator approve the pending phone from the phones page', async () => {
    await adminPage.goto(`${server.baseUrl}/admin/devices.html`);
    const row = adminPage.locator('tr', { hasText: 'Chrome on Android' });
    await row.waitFor();
    assert.match(await row.innerText(), /Hana Youssef/);
    await row.getByRole('button', { name: 'Approve' }).click();
    await adminPage.getByText('Nothing is waiting').waitFor();
  });

  it('checks the phone in on its own, with a signature the server accepts', async () => {
    await phone.getByRole('heading', { name: /You are in LH-101/ }).waitFor({ timeout: 25_000 });
    const countdown = await phone.locator('.countdown').innerText();
    assert.match(countdown, /^(1:)?\d{2}:\d{2}(:\d{2})?$/);
    const admin = await server.admin();
    const [device] = await admin.get('/api/devices');
    assert.equal(device.status, 'approved');
  });

  it('updates the live board without a reload, with the occupant', async () => {
    await board.locator('article.room-card[data-status="occupied"]', { hasText: 'LH-101' }).waitFor({ timeout: 10_000 });
    await board.locator('article.room-card', { hasText: 'Dr. Hana Youssef' }).waitFor({ timeout: 10_000 });
    assert.equal(await board.locator('[data-role="occupied-count"]').innerText(), '1');
    assert.equal(await board.locator('[data-role="available-count"]').innerText(), '0');
  });

  it('shows the same session on the phone-side "my phones" page', async () => {
    await phone.goto(`${server.baseUrl}/devices.html`);
    await phone.getByText('Your room right now').waitFor();
    await phone.locator('.pill', { hasText: 'Checked in' }).waitFor();
    assert.match(await phone.locator('main').innerText(), /LH-101/);
  });

  it('checks out from the phone and frees the room on the board', async () => {
    await phone.getByRole('button', { name: 'Check out now' }).click();
    await phone.locator('.pill', { hasText: 'Not checked in' }).waitFor();
    await board.locator('article.room-card[data-status="available"]', { hasText: 'LH-101' }).waitFor({ timeout: 10_000 });
    assert.equal(await board.locator('[data-role="available-count"]').innerText(), '1');
  });

  it('checks in immediately on the next scan because the phone is already approved', async () => {
    await phone.goto(scanUrl);
    await phone.getByRole('heading', { name: /You are in LH-101/ }).waitFor();
    await phone.getByRole('button', { name: 'Check out now' }).click();
    await phone.getByRole('heading', { name: 'You are checked out' }).waitFor();
  });
});

describe('journey: refusals a person can actually hit', () => {
  it('says so when the QR code is unknown (a valid-looking token the server has never issued)', async () => {
    await phone.goto(`${server.baseUrl}/scan.html?t=ZzZzZzZz98765432_-abcdefgh`);
    await phone.getByRole('heading', { name: 'This code is no longer valid' }).waitFor();
  });

  it('says so when the link is not a room code at all', async () => {
    await phone.goto(`${server.baseUrl}/scan.html?t=short`);
    await phone.getByRole('heading', { name: 'This is not a room code' }).waitFor();
  });

  it('refuses a second person while the room is in use', async () => {
    const admin = await server.admin();
    await admin.post('/api/users', { userType: 'instructor', username: SECOND_INSTRUCTOR.username, fullName: SECOND_INSTRUCTOR.fullName, password: SECOND_INSTRUCTOR.password, employeeId: 'E-1002', title: 'teachingAssistant' });
    // First instructor holds the room…
    await phone.goto(scanUrl);
    await phone.getByRole('heading', { name: /You are in LH-101/ }).waitFor();
    // …a second phone registers, is approved through the API, and is told the room is taken.
    const secondContext = await browser.newContext({ ...devices['iPhone 14'] });
    const second = await secondContext.newPage();
    second.setDefaultTimeout(20_000);
    try {
      await second.goto(scanUrl);
      await signInThroughPage(second, SECOND_INSTRUCTOR);
      await second.getByRole('heading', { name: 'Waiting for approval' }).waitFor();
      for (const pending of await admin.get('/api/devices?status=pending')) await admin.post(`/api/devices/${pending.id}/approve`);
      await second.getByRole('heading', { name: 'This room is already in use' }).waitFor({ timeout: 25_000 });
    } finally {
      await secondContext.close();
    }
  });

  it('shows a revoked phone the way back, which needs a fresh approval', async () => {
    const admin = await server.admin();
    const mine = (await admin.get('/api/devices?status=approved')).find((device) => device.label === 'Chrome on Android');
    await admin.post(`/api/devices/${mine.id}/revoke`);
    await phone.goto(scanUrl);
    await phone.getByRole('heading', { name: 'This phone was removed' }).waitFor();
    await phone.getByRole('button', { name: 'Register this phone again' }).click();
    await phone.getByRole('heading', { name: 'Waiting for approval' }).waitFor();
    assert.equal((await admin.get('/api/devices?status=pending')).length, 1);
  });

  it('keeps ordinary instructors out of administrator pages', async () => {
    await phone.goto(`${server.baseUrl}/admin/users.html`);
    await phone.getByRole('heading', { name: 'You do not have access to this page' }).waitFor();
  });
});

describe('journey: sign-in behaviour', () => {
  it('never redirects off-site, whatever "next" says', async () => {
    const context = await browser.newContext();
    const page = await context.newPage();
    await page.goto(`${server.baseUrl}/index.html?next=https://evil.example/steal`);
    await signInThroughPage(page, ADMIN);
    await page.waitForURL(`${server.baseUrl}/board.html`);
    await context.close();
  });

  it('shows a wrong password as a message, not a crash, and clears the password box', async () => {
    const context = await browser.newContext();
    const page = await context.newPage();
    await page.goto(`${server.baseUrl}/`);
    await signInThroughPage(page, { username: ADMIN.username, password: 'wrong-password' });
    await page.getByRole('alert').waitFor();
    assert.match(await page.getByRole('alert').innerText(), /invalid|incorrect|wrong/i);
    assert.equal(await page.getByLabel('Password').inputValue(), '');
    await context.close();
  });

  it('signs out and then needs a new sign-in', async () => {
    const context = await browser.newContext({ viewport: { width: 1280, height: 800 } });
    const page = await context.newPage();
    await page.goto(`${server.baseUrl}/`);
    await signInThroughPage(page, ADMIN);
    await page.waitForURL('**/board.html');
    await page.getByRole('button', { name: 'Sign out' }).click();
    await page.waitForURL('**/index.html');
    await page.goto(`${server.baseUrl}/board.html`);
    await page.waitForURL('**/index.html?next=*');
    await context.close();
  });
});
