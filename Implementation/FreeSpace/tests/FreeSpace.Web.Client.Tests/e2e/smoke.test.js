import assert from 'node:assert/strict';
import { after, before, describe, it } from 'node:test';
import { ADMIN, launchBrowser, startServer } from './support/harness.js';

describe('smoke: server and browser start', () => {
  let server; let browser;
  before(async () => { server = await startServer(); browser = await launchBrowser(); });
  after(async () => { await browser?.close(); await server?.stop(); });

  it('serves the sign-in page and signs the administrator in', async () => {
    const page = await browser.newPage();
    const violations = [];
    page.on('console', (message) => { if (message.type() === 'error') violations.push(message.text()); });
    await page.goto(`${server.baseUrl}/`);
    await page.getByLabel('Username').fill(ADMIN.username);
    await page.getByLabel('Password').fill(ADMIN.password);
    await page.getByRole('button', { name: 'Sign in' }).click();
    await page.waitForURL('**/board.html');
    await page.getByRole('heading', { name: 'Rooms' }).waitFor();
    assert.deepEqual(violations.filter((text) => !text.includes('401')), []);
  });
});
