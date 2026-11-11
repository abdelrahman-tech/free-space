// Starts the real Free Space web application against a throw-away PostgreSQL database, for browser tests.
// Nothing is mocked: the pages talk to the real API, which talks to a real PostgreSQL 18.

import { spawn, execFileSync } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { createServer } from 'node:net';
import { createRequire } from 'node:module';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const require = createRequire(import.meta.url);
export const { chromium, devices } = require('playwright');

const here = path.dirname(fileURLToPath(import.meta.url));
const repositoryRoot = path.resolve(here, '../../../..');
const webProjectDirectory = path.join(repositoryRoot, 'src/FreeSpace.Web');
const webAssembly = path.join(webProjectDirectory, 'bin/Release/net10.0/FreeSpace.Web.dll');

export const ADMIN = { username: 'admin', password: 'E2e-Admin-Pass-2026!' };

const databaseServer = process.env.FREESPACE_E2E_DB_SERVER ?? 'Host=127.0.0.1;Port=54318;Username=freespace_app;Password=freespace-sandbox-pw';
const psqlEnvironment = () => {
  const value = Object.fromEntries(databaseServer.split(';').map((part) => part.split('=')));
  return { ...process.env, PGHOST: value.Host, PGPORT: value.Port, PGUSER: value.Username, PGPASSWORD: value.Password };
};
const runSql = (sql) => execFileSync('psql', ['-d', 'postgres', '-v', 'ON_ERROR_STOP=1', '-Atc', sql], { env: psqlEnvironment(), stdio: ['ignore', 'pipe', 'pipe'] });

function freePort() {
  return new Promise((resolve, reject) => {
    const probe = createServer();
    probe.once('error', reject);
    probe.listen(0, '127.0.0.1', () => {
      const { port } = probe.address();
      probe.close(() => resolve(port));
    });
  });
}

/** A minimal cookie-keeping API client for seeding data and for asserting on server state. */
export class ApiSession {
  constructor(baseUrl) {
    this.baseUrl = baseUrl;
    this.cookie = '';
  }

  async request(method, route, body) {
    const response = await fetch(`${this.baseUrl}${route}`, {
      method,
      headers: { 'X-Requested-With': 'FreeSpace', ...(body === undefined ? {} : { 'Content-Type': 'application/json' }), ...(this.cookie ? { Cookie: this.cookie } : {}) },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    const setCookie = response.headers.getSetCookie?.() ?? [];
    for (const header of setCookie) if (header.startsWith('fs_session=')) this.cookie = header.split(';')[0];
    const text = await response.text();
    const data = text ? JSON.parse(text) : null;
    if (!response.ok) throw new Error(`${method} ${route} -> ${response.status} ${text}`);
    return data;
  }

  get(route) { return this.request('GET', route); }

  post(route, body) { return this.request('POST', route, body ?? undefined); }

  put(route, body) { return this.request('PUT', route, body); }

  async signIn(username, password) {
    await this.post('/api/auth/login', { username, password });
    return this;
  }
}

/** @returns {Promise<{baseUrl: string, databaseName: string, admin: () => Promise<ApiSession>, stop: () => Promise<void>, output: () => string}>} */
export async function startServer({ extraEnvironment = {} } = {}) {
  const port = await freePort();
  const databaseName = `freespace_e2e_${randomBytes(4).toString('hex')}`;
  runSql(`CREATE DATABASE ${databaseName} ENCODING 'UTF8'`);
  const baseUrl = `http://127.0.0.1:${port}`;

  const child = spawn('dotnet', [webAssembly], {
    cwd: webProjectDirectory,
    env: {
      ...process.env,
      ASPNETCORE_ENVIRONMENT: 'Development',
      Kestrel__Endpoints__Http__Url: baseUrl,
      FreeSpace__ConnectionString: `${databaseServer};Database=${databaseName}`,
      FreeSpace__PublicBaseUrl: baseUrl,
      FreeSpace__SecureCookies: 'false',
      FreeSpace__Bootstrap__AdminUsername: ADMIN.username,
      FreeSpace__Bootstrap__AdminPassword: ADMIN.password,
      FreeSpace__LoginRequestsPerMinute: '1000',
      FreeSpace__ApiRequestsPerMinute: '100000',
      FreeSpace__AutoCheckoutIntervalSeconds: '5',
      Logging__LogLevel__Default: 'Warning',
      ...extraEnvironment,
    },
    stdio: ['ignore', 'pipe', 'pipe'],
  });
  let log = '';
  child.stdout.on('data', (chunk) => { log += chunk; });
  child.stderr.on('data', (chunk) => { log += chunk; });
  let exited = false;
  child.once('exit', () => { exited = true; });

  const deadline = Date.now() + 60_000;
  for (;;) {
    if (exited) throw new Error(`The web application exited during startup:\n${log}`);
    try {
      const response = await fetch(`${baseUrl}/api/health`);
      if (response.ok) break;
    } catch { /* not listening yet */ }
    if (Date.now() > deadline) { child.kill('SIGKILL'); throw new Error(`The web application did not become healthy:\n${log}`); }
    await new Promise((resolve) => setTimeout(resolve, 150));
  }

  return {
    baseUrl,
    databaseName,
    output: () => log,
    admin: () => new ApiSession(baseUrl).signIn(ADMIN.username, ADMIN.password),
    async stop() {
      if (!exited) {
        child.kill('SIGTERM');
        await new Promise((resolve) => { child.once('exit', resolve); setTimeout(() => { child.kill('SIGKILL'); resolve(); }, 15_000); });
      }
      try { runSql(`DROP DATABASE IF EXISTS ${databaseName} WITH (FORCE)`); } catch { /* best effort */ }
    },
  };
}

export async function launchBrowser() {
  return chromium.launch();
}

// ---- a phone without a screen --------------------------------------------------------------------------------------------
// Runs the very same client modules the pages use (key generation, signing, the check-in sequence) in Node, so tests can
// put people into rooms quickly and still exercise real signatures against the real server.

const clientRoot = path.join(webProjectDirectory, 'wwwroot/js/core');
const importClient = (name) => import(path.join(clientRoot, name));

export class HeadlessPhone {
  /** @param {string} baseUrl */
  constructor(baseUrl, { username, password, label = 'Headless test phone' }) {
    this.baseUrl = baseUrl;
    this.credentials = { username, password };
    this.label = label;
    this.cookie = '';
  }

  async open() {
    const [{ createApi, createEndpoints }, { DeviceVault, createMemoryStore }] = await Promise.all([importClient('api.js'), importClient('device-key.js')]);
    const fetchWithCookies = async (url, init) => {
      const response = await fetch(url, { ...init, headers: { ...init.headers, ...(this.cookie ? { Cookie: this.cookie } : {}) } });
      for (const header of response.headers.getSetCookie?.() ?? []) if (header.startsWith('fs_session=')) this.cookie = header.split(';')[0];
      return response;
    };
    this.endpoints = createEndpoints(createApi({ fetchImpl: fetchWithCookies, baseUrl: this.baseUrl }));
    this.vault = new DeviceVault(createMemoryStore());
    const session = await this.endpoints.auth.login(this.credentials);
    this.user = session.user;
    return this;
  }

  /** Registers the phone (first call), or signs and checks in (once approved). @returns the check-in result */
  async scan(qrToken) {
    const { checkInWithDevice } = await importClient('checkin-flow.js');
    return checkInWithDevice({ vault: this.vault, endpoints: this.endpoints, userId: this.user.id, qrToken, label: this.label });
  }
}
