// Visual structure checks in a real browser: alignment, symmetry, font, sizes and overflow at desktop and phone widths.
// Screenshots go to test-results/ui/ so the result can also be looked at.

import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdirSync } from 'node:fs';
import path from 'node:path';
import { after, before, describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';
import { ADMIN, ApiSession, HeadlessPhone, launchBrowser, startServer } from './support/harness.js';

const screenshotDirectory = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../test-results/ui');
mkdirSync(screenshotDirectory, { recursive: true });

const VIEWPORTS = [
  { name: 'desktop', width: 1366, height: 768, isMobile: false, hasTouch: false },
  { name: 'tablet', width: 820, height: 1180, isMobile: true, hasTouch: true },
  { name: 'phone', width: 390, height: 844, isMobile: true, hasTouch: true },
  { name: 'small-phone', width: 320, height: 640, isMobile: true, hasTouch: true },
];

const ROOMS = [
  ['LH-101', 'Science', 1, 'lectureHall', 120], ['LH-102', 'Science', 1, 'lectureHall', 80], ['LH-201', 'Science', 2, 'lectureHall', 200],
  ['LAB-B1', 'Science', -1, 'lab', 30], ['AUD-1', 'Arts', 0, 'lectureHall', 400], ['AR-12', 'Arts', 1, 'lectureHall', 60],
  ['ENG-LAB-3', 'Engineering', 3, 'lab', 24], ['ENG-210', 'Engineering', 2, 'lectureHall', 90], ['ENG-211', 'Engineering', 2, 'lectureHall', 90],
];

let server; let browser; let admin; let rooms; let adminCookie; let instructorCookie; let scanUrl;

before(async () => {
  server = await startServer();
  browser = await launchBrowser();
  admin = await server.admin();
  adminCookie = admin.cookie.split('=')[1];

  rooms = [];
  for (const [code, building, floor, roomType, capacity] of ROOMS) {
    rooms.push(await admin.post('/api/rooms', { roomType, code, building, floor, capacity, defaultDurationMinutes: 90, isAmphitheater: capacity > 300, labType: roomType === 'lab' ? 'Networks' : null }));
  }
  const monday = '2026-01-01';
  const lastDay = '2027-12-31';
  await admin.post('/api/schedule', { roomId: rooms[0].id, dayOfWeek: 'sunday', startTime: '09:00', endTime: '10:30', courseCode: 'CS101', effectiveFrom: monday, effectiveTo: lastDay });
  await admin.post('/api/schedule', { roomId: rooms[0].id, dayOfWeek: 'tuesday', startTime: '11:00', endTime: '12:30', courseCode: 'CS205', effectiveFrom: monday, effectiveTo: lastDay });
  await admin.post('/api/schedule', { roomId: rooms[4].id, dayOfWeek: 'sunday', startTime: '13:00', endTime: '15:00', courseCode: 'MATH-1', effectiveFrom: monday, effectiveTo: lastDay });

  // Three people check in for real (registration, approval, signed check-in), one with an Arabic name.
  const people = [
    { username: 'dr.hana', fullName: 'Hana Youssef', title: 'doctor', room: 0 },
    { username: 'ta.omar', fullName: 'Omar Said', title: 'teachingAssistant', room: 4 },
    { username: 'dr.layla', fullName: 'ليلى محمود', title: 'doctor', room: 6 },
  ];
  for (const person of people) {
    await admin.post('/api/users', { userType: 'instructor', username: person.username, fullName: person.fullName, password: 'Layout-Pass-1', employeeId: `E-${person.username}`, title: person.title });
    const phone = await new HeadlessPhone(server.baseUrl, { username: person.username, password: 'Layout-Pass-1' }).open();
    const token = new URL((await admin.get(`/api/rooms/${rooms[person.room].id}`)).qrCode.payload).searchParams.get('t');
    await phone.scan(token); // registers, pending
    for (const pending of await admin.get('/api/devices?status=pending')) await admin.post(`/api/devices/${pending.id}/approve`);
    const result = await phone.scan(token);
    assert.equal(result.outcome, 'checked-in');
    if (person.username === 'ta.omar') { instructorCookie = phone.cookie.split('=')[1]; scanUrl = (await admin.get(`/api/rooms/${rooms[1].id}`)).qrCode.payload; }
  }
  // Two more phones registered by one instructor and left pending (below the cap of five live devices): long names and wide status
  // pills in every device list. They belong to dr.hana, not the instructor the browser tests sign in as, who registers a phone per viewport.
  const hallToken = new URL((await admin.get(`/api/rooms/${rooms[0].id}`)).qrCode.payload).searchParams.get('t');
  for (const label of ['Samsung Galaxy S24 Ultra (personal phone)', 'Old tablet']) {
    const extra = await new HeadlessPhone(server.baseUrl, { username: 'dr.hana', password: 'Layout-Pass-1', label }).open();
    assert.equal((await extra.scan(hallToken)).outcome, 'awaiting-approval');
  }
  await admin.post('/api/reports', { from: '2026-10-01', to: '2026-11-08' });
});

after(async () => {
  await browser?.close();
  await server?.stop();
});

/** Reads the QR code out of a screenshot with OpenCV when it is installed (returns null when it is not, so the test still runs elsewhere). */
function decodeQr(imagePath) {
  try {
    return execFileSync('python3', ['-I', '-c', 'import sys,cv2;print(cv2.QRCodeDetector().detectAndDecode(cv2.imread(sys.argv[1]))[0],end="")', imagePath], { encoding: 'utf8' });
  } catch { return null; }
}

const adminPages = ['/board.html', '/account.html', '/admin/rooms.html', '/admin/schedule.html', '/admin/devices.html', '/admin/users.html', '/admin/reports.html'];
const instructorPages = ['/devices.html', '/board.html'];

async function openContext(viewport, cookieValue) {
  const context = await browser.newContext({ viewport: { width: viewport.width, height: viewport.height }, isMobile: viewport.isMobile, hasTouch: viewport.hasTouch, deviceScaleFactor: 1 });
  if (cookieValue) await context.addCookies([{ name: 'fs_session', value: cookieValue, url: server.baseUrl }]);
  return context;
}

/** Runs inside the page: returns every structural problem it can find. */
function inspectPage() {
  const problems = [];
  const root = document.documentElement;
  const viewportWidth = root.clientWidth;
  if (root.scrollWidth > viewportWidth + 1) problems.push(`horizontal scroll: scrollWidth ${root.scrollWidth} > ${viewportWidth}`);

  const visible = (element) => { const box = element.getBoundingClientRect(); const style = getComputedStyle(element); return box.width > 0 && box.height > 0 && style.visibility !== 'hidden' && style.display !== 'none'; };
  const insideScroller = (element) => Boolean(element.closest('.table-wrap'));

  for (const element of document.body.querySelectorAll('*')) {
    if (!visible(element) || insideScroller(element)) continue;
    const box = element.getBoundingClientRect();
    if (box.right > viewportWidth + 1 || box.left < -1) problems.push(`outside viewport: <${element.tagName.toLowerCase()} class="${element.className}"> ${Math.round(box.left)}..${Math.round(box.right)}`);
  }

  const families = new Set();
  const small = [];
  const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
  for (let node = walker.nextNode(); node; node = walker.nextNode()) {
    if (!node.textContent.trim()) continue;
    const element = node.parentElement;
    if (!element || !visible(element) || element.closest('noscript, script, style')) continue;
    const style = getComputedStyle(element);
    families.add(style.fontFamily.split(',')[0].replaceAll('"', '').trim());
    if (parseFloat(style.fontSize) < 15.99) small.push(`${element.tagName.toLowerCase()}.${element.className}: ${style.fontSize} "${node.textContent.trim().slice(0, 30)}"`);
  }
  for (const field of document.querySelectorAll('input:not([type=hidden]), select, textarea, button')) {
    if (visible(field)) families.add(getComputedStyle(field).fontFamily.split(',')[0].replaceAll('"', '').trim());
  }
  if (families.size !== 1) problems.push(`font families in use: ${[...families].join(' | ')}`);
  if (small.length) problems.push(`text below 16px: ${small.slice(0, 5).join('; ')}`);

  const targets = [...document.querySelectorAll('button, a.btn, input:not([type=hidden]):not([type=checkbox]), select, .site-nav a')].filter(visible);
  const tooSmall = targets.filter((target) => target.getBoundingClientRect().height < 43.9).map((target) => `${target.tagName.toLowerCase()}.${target.className} ${Math.round(target.getBoundingClientRect().height)}px "${(target.textContent || target.name || '').trim().slice(0, 20)}"`);
  if (tooSmall.length) problems.push(`touch targets under 44px: ${tooSmall.slice(0, 5).join('; ')}`);

  // Short labels must stay on one line (a brand or a button that breaks as "Men / u" is broken, even when nothing overflows).
  const wrapped = [];
  for (const element of document.querySelectorAll('button, .btn, .pill, .site-nav a, .brand, .menu-toggle, th')) {
    if (!visible(element) || insideScroller(element)) continue;
    const range = document.createRange();
    range.selectNodeContents(element);
    const lineTops = new Set([...range.getClientRects()].filter((box) => box.width > 0 && box.height > 0 && box.height < 40).map((box) => Math.round(box.top / 6)));
    if (lineTops.size > 1) wrapped.push(`${element.tagName.toLowerCase()}.${element.className} "${element.textContent.trim().slice(0, 24)}" spans ${lineTops.size} lines`);
  }
  if (wrapped.length) problems.push(`labels broken over several lines: ${wrapped.slice(0, 5).join('; ')}`);

  // Words are never broken in the middle ("Administrato / r") and codes or time ranges never split at a dash ("09:00– / 10:30"):
  // every table cell must be at least as wide as each whitespace-delimited token in it.
  const brokenWords = [];
  for (const cell of document.querySelectorAll('td, th')) {
    if (!visible(cell) || cell.closest('.visually-hidden') || cell.matches('.visually-hidden')) continue;
    const words = new Set();
    const textWalker = document.createTreeWalker(cell, NodeFilter.SHOW_TEXT);
    for (let node = textWalker.nextNode(); node; node = textWalker.nextNode()) {
      if (node.parentElement.closest('.visually-hidden')) continue;
      for (const word of node.textContent.split(/\s+/)) if (word.length > 5) words.add(word);
    }
    if (!words.size) continue;
    const style = getComputedStyle(cell);
    const available = cell.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
    const probe = document.createElement('span');
    probe.style.cssText = 'position:absolute;visibility:hidden;white-space:nowrap;';
    cell.append(probe);
    for (const word of words) {
      probe.textContent = word;
      const wordWidth = probe.getBoundingClientRect().width;
      if (wordWidth > available + 1) brokenWords.push(`"${word}"`);
    }
    probe.remove();
  }
  if (brokenWords.length) problems.push(`a word is wider than its table cell and gets cut: ${[...new Set(brokenWords)].slice(0, 5).join(', ')}`);

  // Right-to-left names (the seed data has one) must be isolated in their own <bdi>: a cell or card that flips to RTL mirrors its label and alignment.
  const flipped = [...document.querySelectorAll('main *')].filter((element) => visible(element) && getComputedStyle(element).direction === 'rtl' && !element.closest('bdi'));
  if (flipped.length) problems.push(`layout direction flipped to RTL outside <bdi>: ${flipped.slice(0, 3).map((element) => `${element.tagName.toLowerCase()}.${element.className}`).join(', ')}`);

  // A pill must sit wholly inside the card or cell that holds it.
  const clipped = [];
  for (const pill of document.querySelectorAll('.pill')) {
    if (!visible(pill)) continue;
    const holder = pill.closest('.card, .table-wrap, td');
    if (!holder) continue;
    const pillBox = pill.getBoundingClientRect();
    const holderBox = holder.getBoundingClientRect();
    if (pillBox.right > holderBox.right - 1 || pillBox.left < holderBox.left + 1 || pill.scrollWidth > pill.clientWidth + 1) clipped.push(`"${pill.textContent.trim()}" ${Math.round(pillBox.left)}..${Math.round(pillBox.right)} in ${Math.round(holderBox.left)}..${Math.round(holderBox.right)}`);
  }
  if (clipped.length) problems.push(`pills cut off: ${clipped.slice(0, 5).join('; ')}`);

  const column = document.querySelector('main.container, .center-stage > .card');
  if (column) {
    const box = column.getBoundingClientRect();
    const leftGap = box.left;
    const rightGap = viewportWidth - box.right;
    if (Math.abs(leftGap - rightGap) > 1.5) problems.push(`unequal side gutters: ${leftGap.toFixed(1)} vs ${rightGap.toFixed(1)}`);
    if (leftGap < 12) problems.push(`gutter under 12px: ${leftGap.toFixed(1)}`);
  }
  return problems;
}

async function visit(context, route, viewportName, failures, { afterLoad = null, tag = '' } = {}) {
  const page = await context.newPage();
  const issues = [];
  page.on('pageerror', (error) => issues.push(`script error: ${error.message}`));
  page.on('console', (message) => { if (message.type() === 'error' && !message.text().includes('401')) issues.push(`console: ${message.text()}`); });
  await page.goto(`${server.baseUrl}${route}`);
  await page.locator('main, .center-stage').first().waitFor();
  await page.waitForLoadState('networkidle').catch(() => {});
  await page.evaluate(() => document.fonts.ready);
  // let live content settle
  if (afterLoad) await afterLoad(page);
  await page.waitForTimeout(400);
  issues.push(...await page.evaluate(inspectPage));
  const fontLoaded = await page.evaluate(() => [...document.fonts].some((face) => face.family.includes('Bricolage') && face.status === 'loaded'));
  if (!fontLoaded) issues.push('Bricolage Grotesque was not loaded');
  await page.screenshot({ path: path.join(screenshotDirectory, `${viewportName}${route.replaceAll('/', '-').replace('.html', '')}${tag}.png`), fullPage: true });
  if (issues.length) failures.push(`${viewportName} ${route}:\n   ${issues.join('\n   ')}`);
  return page;
}

for (const viewport of VIEWPORTS) {
  describe(`layout at ${viewport.name} (${viewport.width}x${viewport.height})`, () => {
    it('keeps administrator pages aligned, readable and inside the viewport', async () => {
      const context = await openContext(viewport, adminCookie);
      const failures = [];
      for (const route of adminPages) await (await visit(context, route, viewport.name, failures)).close();
      // The report itself: summary tiles, meters, the per-room table and the opened daily detail.
      await (await visit(context, '/admin/reports.html', viewport.name, failures, {
        tag: '-result',
        afterLoad: async (page) => {
          await page.getByRole('button', { name: 'View' }).first().click();
          await page.locator('#report-result .kpi-grid').waitFor();
          await page.locator('#report-result details > summary').click();
        },
      })).close();
      await context.close();
      assert.deepEqual(failures, [], failures.join('\n'));
    });

    it('keeps instructor pages and the check-in screen aligned and readable', async () => {
      const context = await openContext(viewport, instructorCookie);
      const failures = [];
      for (const route of instructorPages) await (await visit(context, route, `${viewport.name}-instructor`, failures)).close();
      const scanRoute = new URL(scanUrl).pathname + new URL(scanUrl).search;
      await (await visit(context, scanRoute, `${viewport.name}-instructor`, failures)).close();
      await context.close();
      assert.deepEqual(failures, [], failures.join('\n'));
    });

    it('keeps the sign-in page aligned and readable', async () => {
      const context = await openContext(viewport, null);
      const failures = [];
      await (await visit(context, '/index.html', viewport.name, failures)).close();
      await context.close();
      assert.deepEqual(failures, [], failures.join('\n'));
    });

    it('centres the sign-in card horizontally', async () => {
      const context = await openContext(viewport, null);
      const page = await context.newPage();
      await page.goto(`${server.baseUrl}/index.html`);
      const offset = await page.locator('.auth-card').evaluate((card) => (card.getBoundingClientRect().left + card.getBoundingClientRect().right) / 2 - document.documentElement.clientWidth / 2);
      assert.ok(Math.abs(offset) <= 1, `card is ${offset}px off-centre`);
      await context.close();
    });
  });
}

describe('board geometry', () => {
  for (const viewport of VIEWPORTS) {
    it(`aligns the summary tiles, filters and room cards at ${viewport.name}`, async () => {
      const context = await openContext(viewport, adminCookie);
      const page = await context.newPage();
      await page.goto(`${server.baseUrl}/board.html`);
      await page.locator('article.room-card').first().waitFor();

      const geometry = await page.evaluate(() => {
        const boxes = (selector) => [...document.querySelectorAll(selector)].map((element) => { const box = element.getBoundingClientRect(); return { left: box.left, right: box.right, top: box.top, width: box.width, height: box.height }; });
        const grids = [...document.querySelectorAll('.room-grid')].map((grid) => ({ box: grid.getBoundingClientRect().toJSON(), cards: [...grid.children].map((card) => card.getBoundingClientRect().toJSON()) }));
        return { tiles: boxes('.summary-tile'), filters: boxes('.filter-bar > .field'), grids, container: document.querySelector('main').getBoundingClientRect().toJSON() };
      });

      assert.equal(geometry.tiles.length, 3);
      assert.ok(geometry.tiles.every((tile) => Math.abs(tile.width - geometry.tiles[0].width) <= 1), 'summary tiles have unequal widths');
      assert.ok(geometry.tiles.every((tile) => Math.abs(tile.height - geometry.tiles[0].height) <= 1), 'summary tiles have unequal heights');
      assert.ok(geometry.tiles.every((tile) => Math.abs(tile.top - geometry.tiles[0].top) <= 1), 'summary tiles are not on one row');
      assert.ok(Math.abs(geometry.tiles[0].left - geometry.container.left) <= 1 && Math.abs(geometry.tiles[2].right - geometry.container.right) <= 1, 'summary tiles do not span the container');

      const rows = new Map();
      for (const filter of geometry.filters) rows.set(Math.round(filter.top), [...(rows.get(Math.round(filter.top)) ?? []), filter]);
      for (const row of rows.values()) assert.ok(row.every((filter) => Math.abs(filter.width - row[0].width) <= 1), 'filters in a row have unequal widths');

      assert.equal(geometry.grids.length, 3, 'one section per building');
      for (const grid of geometry.grids) {
        const widths = grid.cards.map((card) => card.width);
        assert.ok(widths.every((width) => Math.abs(width - widths[0]) <= 1), `cards have unequal widths: ${widths.map(Math.round)}`);
        const byRow = new Map();
        for (const card of grid.cards) byRow.set(Math.round(card.top), [...(byRow.get(Math.round(card.top)) ?? []), card]);
        for (const row of byRow.values()) assert.ok(row.every((card) => Math.abs(card.height - row[0].height) <= 1), 'cards in a row have unequal heights');
        const fullRow = [...byRow.values()].sort((first, second) => second.length - first.length)[0];
        const leftGap = fullRow[0].left - grid.box.left;
        const rightGap = grid.box.right - fullRow.at(-1).right;
        assert.ok(Math.abs(leftGap - rightGap) <= 1.5, `card grid is not centred: ${leftGap.toFixed(1)} vs ${rightGap.toFixed(1)}`);
      }
      await context.close();
    });
  }
});

describe('header and menu', () => {
  it('centres the menu under the brand row on desktop, with the person at the right edge', async () => {
    const context = await openContext(VIEWPORTS[0], adminCookie);
    const page = await context.newPage();
    await page.goto(`${server.baseUrl}/board.html`);
    await page.locator('.site-nav a').first().waitFor();
    const geometry = await page.evaluate(() => {
      const box = (selector) => document.querySelector(selector).getBoundingClientRect().toJSON();
      const links = [...document.querySelectorAll('.site-nav a')].map((link) => link.getBoundingClientRect().toJSON());
      return { inner: box('.header-inner'), brand: box('.brand'), user: box('.user-box'), nav: box('.site-nav'), first: links[0], last: links.at(-1), rows: new Set(links.map((link) => Math.round(link.top))).size, toggle: getComputedStyle(document.querySelector('.menu-toggle')).display };
    });
    assert.equal(geometry.toggle, 'none');
    assert.ok(Math.abs(geometry.brand.left - geometry.inner.left) <= 1, 'brand is not at the left edge');
    assert.ok(Math.abs(geometry.user.right - geometry.inner.right) <= 1, 'user box is not at the right edge');
    assert.ok(Math.abs((geometry.first.left + geometry.last.right) / 2 - (geometry.inner.left + geometry.inner.right) / 2) <= 2, 'menu items are not centred');
    assert.equal(geometry.rows, 1, 'menu wraps onto several rows');
    await context.close();
  });

  it('folds the menu behind a button on a phone and opens it on tap', async () => {
    const context = await openContext(VIEWPORTS[2], adminCookie);
    const page = await context.newPage();
    await page.goto(`${server.baseUrl}/board.html`);
    const toggle = page.getByRole('button', { name: 'Menu' });
    await toggle.waitFor();
    assert.equal(await page.locator('.site-nav').isVisible(), false);
    assert.equal(await toggle.getAttribute('aria-expanded'), 'false');
    await toggle.tap();
    assert.equal(await page.locator('.site-nav').isVisible(), true);
    assert.equal(await toggle.getAttribute('aria-expanded'), 'true');
    const links = await page.locator('.site-nav a').evaluateAll((items) => items.map((item) => item.getBoundingClientRect().toJSON()));
    assert.ok(links.every((link) => Math.abs(link.width - links[0].width) <= 1), 'menu links have unequal widths');
    await context.close();
  });
});

describe('QR dialog geometry', () => {
  for (const viewport of [VIEWPORTS[0], VIEWPORTS[2], VIEWPORTS[3]]) {
    it(`centres a square QR image in its dialog at ${viewport.name}`, async () => {
      const context = await openContext(viewport, adminCookie);
      const page = await context.newPage();
      await page.goto(`${server.baseUrl}/admin/rooms.html`);
      await page.locator('[data-room-id]').first().waitFor();
      await page.locator('[data-room-id]').first().getByRole('button', { name: 'QR code' }).click();
      await page.waitForFunction(() => { const img = document.querySelector('dialog .qr-frame img'); return img && img.complete && img.naturalWidth > 0; });
      const geometry = await page.evaluate(() => {
        const frame = document.querySelector('dialog .qr-frame').getBoundingClientRect();
        const dialog = document.querySelector('dialog').getBoundingClientRect();
        const image = document.querySelector('dialog .qr-frame img').getBoundingClientRect();
        return { frame: frame.toJSON(), dialog: dialog.toJSON(), image: image.toJSON(), viewport: document.documentElement.clientWidth };
      });
      assert.ok(Math.abs((geometry.frame.left + geometry.frame.right) / 2 - (geometry.dialog.left + geometry.dialog.right) / 2) <= 1, 'QR frame is not centred in the dialog');
      assert.ok(Math.abs(geometry.frame.width - geometry.frame.height) <= 1, 'QR frame is not square');
      assert.ok(Math.abs(geometry.image.width - geometry.image.height) <= 1, 'QR image is not square');
      assert.ok(Math.abs((geometry.dialog.left + geometry.dialog.right) / 2 - geometry.viewport / 2) <= 1, 'dialog is not centred on screen');
      assert.ok(geometry.dialog.left >= 8 && geometry.dialog.right <= geometry.viewport - 8, 'dialog touches the screen edge');
      const shot = path.join(screenshotDirectory, `${viewport.name}-qr-dialog.png`);
      await page.screenshot({ path: shot });
      const expected = (await admin.get(`/api/rooms/${await page.locator('[data-room-id]').first().getAttribute('data-room-id')}`)).qrCode.payload;
      const decoded = decodeQr(shot);
      if (decoded !== null) assert.equal(decoded, expected, 'the code on screen does not decode to the room link');
      await context.close();
    });
  }
});
