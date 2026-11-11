import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import { ApiError, createApi, createEndpoints } from '../../../src/FreeSpace.Web/wwwroot/js/core/api.js';

const GUID = '3f2504e0-4f89-11d3-9a0c-0305e82c3301';
const json = (status, body, headers = {}) => new Response(body === undefined ? null : JSON.stringify(body), {
  status, headers: { 'Content-Type': 'application/json', ...headers },
});
const problem = (status, body, headers = {}) => new Response(JSON.stringify(body), {
  status, headers: { 'Content-Type': 'application/problem+json', ...headers },
});

/** A fetch double that records each call and replies with the next queued response (or throws it). */
function fakeFetch(...replies) {
  const calls = [];
  const fetchImpl = async (url, init) => {
    calls.push({ url, init });
    const next = replies.length > 1 ? replies.shift() : replies[0];
    const reply = typeof next === 'function' ? await next(url, init) : next;
    if (reply instanceof Error) throw reply;
    // The last queued reply is sticky; a Response body can be read once, so hand out clones of it.
    return reply instanceof Response && replies.length === 1 ? reply.clone() : reply;
  };
  return { fetchImpl, calls };
}

describe('ApiError', () => {
  it('prefers detail, then title, then a default for its message', () => {
    assert.equal(new ApiError({ status: 400, title: 'T', detail: 'D' }).message, 'D');
    assert.equal(new ApiError({ status: 400, title: 'T' }).message, 'T');
    assert.match(new ApiError({ status: 404 }).message, /no longer exists/);
  });
  it('has a friendly default for each important status', () => {
    for (const [status, pattern] of [[0, /Cannot reach/], [401, /Sign in/], [403, /permission/], [409, /conflicts/], [429, /Too many/], [503, /server had a problem/], [418, /could not be completed/]]) {
      assert.match(new ApiError({ status }).message, pattern, String(status));
    }
  });
  it('exposes status predicates', () => {
    assert.equal(new ApiError({ status: 0 }).isNetworkFailure, true);
    assert.equal(new ApiError({ status: 401 }).isUnauthorized, true);
    assert.equal(new ApiError({ status: 403 }).isForbidden, true);
    assert.equal(new ApiError({ status: 404 }).isNotFound, true);
    assert.equal(new ApiError({ status: 429 }).isRateLimited, true);
    assert.equal(new ApiError({ status: 500 }).isServerFault, true);
  });
  it('only reports "room occupied" for a 409 with the ROOM_OCCUPIED code', () => {
    assert.equal(new ApiError({ status: 409, code: 'ROOM_OCCUPIED' }).isRoomOccupied, true);
    assert.equal(new ApiError({ status: 409 }).isRoomOccupied, false);
    assert.equal(new ApiError({ status: 400, code: 'ROOM_OCCUPIED' }).isRoomOccupied, false);
  });
  it('is a real Error with a name and a cause', () => {
    const cause = new Error('boom');
    const error = new ApiError({ status: 0, cause });
    assert.ok(error instanceof Error);
    assert.equal(error.name, 'ApiError');
    assert.equal(error.cause, cause);
  });
  it('defaults to a network failure with no field errors', () => {
    const error = new ApiError();
    assert.equal(error.status, 0);
    assert.deepEqual(error.fieldErrors, {});
  });
});

describe('request: outgoing message', () => {
  it('always sends the CSRF marker, JSON accept header, same-origin credentials and no caching', async () => {
    const { fetchImpl, calls } = fakeFetch(json(200, {}));
    await createApi({ fetchImpl }).get('/api/rooms');
    const { url, init } = calls[0];
    assert.equal(url, '/api/rooms');
    assert.equal(init.method, 'GET');
    assert.equal(init.headers['X-Requested-With'], 'FreeSpace');
    assert.match(init.headers.Accept, /application\/json/);
    assert.equal(init.credentials, 'same-origin');
    assert.equal(init.cache, 'no-store');
  });
  it('sends a JSON body with a content type only when there is a body', async () => {
    const { fetchImpl, calls } = fakeFetch(json(200, {}));
    const api = createApi({ fetchImpl });
    await api.post('/api/x', { a: 1 });
    await api.post('/api/x');
    assert.equal(calls[0].init.body, '{"a":1}');
    assert.equal(calls[0].init.headers['Content-Type'], 'application/json');
    assert.equal(calls[1].init.body, undefined);
    assert.equal(calls[1].init.headers['Content-Type'], undefined);
  });
  it('sends falsy bodies such as 0, false and "" instead of dropping them', async () => {
    const { fetchImpl, calls } = fakeFetch(json(200, {}));
    const api = createApi({ fetchImpl });
    await api.put('/api/x', 0);
    await api.put('/api/x', false);
    await api.put('/api/x', '');
    assert.deepEqual(calls.map((call) => call.init.body), ['0', 'false', '""']);
  });
  it('builds the query string, skipping empty values and escaping the rest', async () => {
    const { fetchImpl, calls } = fakeFetch(json(200, []));
    await createApi({ fetchImpl }).get('/api/users', { query: { type: 'instructor', q: 'a b&c', none: null, blank: '', skip: undefined, zero: 0 } });
    assert.equal(calls[0].url, '/api/users?type=instructor&q=a+b%26c&zero=0');
  });
  it('adds no question mark when every query value is empty', async () => {
    const { fetchImpl, calls } = fakeFetch(json(200, []));
    await createApi({ fetchImpl }).get('/api/users', { query: { type: undefined } });
    assert.equal(calls[0].url, '/api/users');
  });
  it('uses the configured base URL', async () => {
    const { fetchImpl, calls } = fakeFetch(json(200, {}));
    await createApi({ fetchImpl, baseUrl: 'http://localhost:5000' }).get('/api/rooms');
    assert.equal(calls[0].url, 'http://localhost:5000/api/rooms');
  });
  it('refuses paths that could send the marker header to another origin', async () => {
    const { fetchImpl, calls } = fakeFetch(json(200, {}));
    const api = createApi({ fetchImpl });
    for (const bad of ['https://evil.example/', '//evil.example/x', 'api/rooms', '/api\\x', '/api/\r\nX: y', '', null, undefined]) {
      await assert.rejects(() => api.get(bad), TypeError, String(bad));
    }
    assert.equal(calls.length, 0);
  });
});

describe('request: successful replies', () => {
  it('parses JSON bodies', async () => {
    const { fetchImpl } = fakeFetch(json(200, { id: GUID }));
    assert.deepEqual(await createApi({ fetchImpl }).get('/api/x'), { id: GUID });
  });
  it('returns null for 204 No Content', async () => {
    const { fetchImpl } = fakeFetch(new Response(null, { status: 204 }));
    assert.equal(await createApi({ fetchImpl }).post('/api/auth/logout'), null);
  });
  it('returns null for an empty 200 body', async () => {
    const { fetchImpl } = fakeFetch(new Response('', { status: 200 }));
    assert.equal(await createApi({ fetchImpl }).get('/api/x'), null);
  });
  it('returns text when asked, without trying to parse it', async () => {
    const { fetchImpl } = fakeFetch(new Response('<svg/>', { status: 200, headers: { 'Content-Type': 'image/svg+xml' } }));
    assert.equal(await createApi({ fetchImpl }).get('/api/rooms/x/qr.svg', { responseType: 'text' }), '<svg/>');
  });
  it('turns malformed JSON in a success reply into a BAD_RESPONSE error', async () => {
    const { fetchImpl } = fakeFetch(new Response('{not json', { status: 200 }));
    await assert.rejects(() => createApi({ fetchImpl }).get('/api/x'), (error) => error instanceof ApiError && error.code === 'BAD_RESPONSE' && error.status === 200);
  });
  it('keeps a JSON null body as null', async () => {
    const { fetchImpl } = fakeFetch(new Response('null', { status: 200 }));
    assert.equal(await createApi({ fetchImpl }).get('/api/x'), null);
  });
});

describe('request: failures', () => {
  it('reads problem+json: detail, code, trace id and field errors (first message per field)', async () => {
    const { fetchImpl } = fakeFetch(problem(400, { title: 'The request is not valid.', detail: 'Room code is required.', errors: { code: ['Room code is required.', 'second'], floor: ['Bad floor'] }, traceId: 'abc' }));
    await assert.rejects(() => createApi({ fetchImpl }).post('/api/rooms', {}), (error) => {
      assert.equal(error.status, 400);
      assert.equal(error.message, 'Room code is required.');
      assert.deepEqual(error.fieldErrors, { code: 'Room code is required.', floor: 'Bad floor' });
      assert.equal(error.traceId, 'abc');
      return true;
    });
  });
  it('carries the machine-readable code', async () => {
    const { fetchImpl } = fakeFetch(problem(409, { title: 'The room is occupied.', code: 'ROOM_OCCUPIED' }));
    await assert.rejects(() => createApi({ fetchImpl }).post('/api/checkin', {}), (error) => error.isRoomOccupied);
  });
  it('survives a non-JSON error page such as a proxy 502', async () => {
    const { fetchImpl } = fakeFetch(new Response('<html>Bad gateway</html>', { status: 502, headers: { 'Content-Type': 'text/html' } }));
    await assert.rejects(() => createApi({ fetchImpl }).get('/api/x'), (error) => error.status === 502 && /server had a problem/.test(error.message));
  });
  it('survives a JSON content type with a broken body', async () => {
    const { fetchImpl } = fakeFetch(new Response('{oops', { status: 500, headers: { 'Content-Type': 'application/problem+json' } }));
    await assert.rejects(() => createApi({ fetchImpl }).get('/api/x'), (error) => error.status === 500 && error.fieldErrors && Object.keys(error.fieldErrors).length === 0);
  });
  it('ignores hostile or malformed problem fields', async () => {
    const { fetchImpl } = fakeFetch(problem(400, { title: 5, detail: { x: 1 }, code: [], errors: { a: [1, null], b: 'plain', c: { nested: true } }, traceId: 7 }));
    await assert.rejects(() => createApi({ fetchImpl }).get('/api/x'), (error) => {
      assert.equal(error.code, null);
      assert.equal(error.traceId, null);
      assert.deepEqual(error.fieldErrors, { b: 'plain' });
      return true;
    });
  });
  it('treats a JSON array problem body as having no fields', async () => {
    const { fetchImpl } = fakeFetch(problem(400, ['x']));
    await assert.rejects(() => createApi({ fetchImpl }).get('/api/x'), (error) => error.status === 400 && error.code === null);
  });
  it('reads Retry-After on 429 as whole seconds and ignores nonsense values', async () => {
    const good = fakeFetch(problem(429, { title: 'Too many attempts.' }, { 'Retry-After': '17' }));
    await assert.rejects(() => createApi({ fetchImpl: good.fetchImpl }).post('/api/auth/login', {}), (error) => error.retryAfterSeconds === 17 && error.isRateLimited);
    for (const bad of ['soon', '-5', '1.5', '', 'Wed, 21 Oct 2026 07:28:00 GMT']) {
      const { fetchImpl } = fakeFetch(problem(429, {}, { 'Retry-After': bad }));
      await assert.rejects(() => createApi({ fetchImpl }).get('/api/x'), (error) => error.retryAfterSeconds === null, bad);
    }
  });
  it('wraps a network failure as status 0 with the original error as the cause', async () => {
    const cause = new TypeError('Failed to fetch');
    const { fetchImpl } = fakeFetch(cause);
    await assert.rejects(() => createApi({ fetchImpl }).get('/api/x'), (error) => error.isNetworkFailure && error.code === 'NETWORK' && error.cause === cause);
  });
  it('wraps a connection that dies while the body is being read', async () => {
    const broken = { ok: true, status: 200, headers: new Headers(), text: async () => { throw new TypeError('terminated'); } };
    const { fetchImpl } = fakeFetch(broken);
    await assert.rejects(() => createApi({ fetchImpl }).get('/api/x'), (error) => error.isNetworkFailure);
  });
});

describe('request: unauthorized handling', () => {
  it('calls onUnauthorized once for a 401 and still throws', async () => {
    const seen = [];
    const { fetchImpl } = fakeFetch(problem(401, { title: 'Authentication failed.' }));
    const api = createApi({ fetchImpl, onUnauthorized: (error) => seen.push(error.status) });
    await assert.rejects(() => api.get('/api/auth/me'), (error) => error.isUnauthorized);
    assert.deepEqual(seen, [401]);
  });
  it('does not call it for other statuses', async () => {
    const seen = [];
    const { fetchImpl } = fakeFetch(problem(403, {}), problem(500, {}), problem(404, {}));
    const api = createApi({ fetchImpl, onUnauthorized: () => seen.push(1) });
    for (let attempt = 0; attempt < 3; attempt += 1) await assert.rejects(() => api.get('/api/x'));
    assert.deepEqual(seen, []);
  });
  it('skips the callback when the caller handles 401 itself (login)', async () => {
    const seen = [];
    const { fetchImpl } = fakeFetch(problem(401, { detail: 'Invalid username or password.' }));
    const api = createApi({ fetchImpl, onUnauthorized: () => seen.push(1) });
    await assert.rejects(() => createEndpoints(api).auth.login({ username: 'a', password: 'b' }), (error) => error.message === 'Invalid username or password.');
    assert.deepEqual(seen, []);
  });
  it('still throws the real error when the handler itself throws', async () => {
    const { fetchImpl } = fakeFetch(problem(401, {}));
    const api = createApi({ fetchImpl, onUnauthorized: () => { throw new Error('handler bug'); } });
    await assert.rejects(() => api.get('/api/x'), (error) => error instanceof ApiError && error.status === 401);
  });
  it('does not call the callback for a successful reply', async () => {
    const seen = [];
    const { fetchImpl } = fakeFetch(json(200, {}));
    await createApi({ fetchImpl, onUnauthorized: () => seen.push(1) }).get('/api/x');
    assert.deepEqual(seen, []);
  });
});

describe('request: cancellation and timeouts', () => {
  const hang = (_url, init) => new Promise((_resolve, reject) => {
    init.signal.addEventListener('abort', () => reject(init.signal.reason ?? new DOMException('Aborted', 'AbortError')), { once: true });
  });
  it('times out a hung request with a TIMEOUT error', async () => {
    const { fetchImpl } = fakeFetch(hang);
    await assert.rejects(() => createApi({ fetchImpl, timeoutMs: 20 }).get('/api/x'), (error) => error instanceof ApiError && error.code === 'TIMEOUT' && error.isNetworkFailure);
  });
  it('lets the caller cancel and rethrows the abort untouched (not an ApiError)', async () => {
    const { fetchImpl } = fakeFetch(hang);
    const controller = new AbortController();
    const pending = createApi({ fetchImpl, timeoutMs: 0 }).get('/api/x', { signal: controller.signal });
    controller.abort();
    await assert.rejects(() => pending, (error) => !(error instanceof ApiError) && error.name === 'AbortError');
  });
  it('rejects immediately if the signal is already aborted, without calling fetch', async () => {
    const { fetchImpl, calls } = fakeFetch(json(200, {}));
    const controller = new AbortController();
    controller.abort();
    await assert.rejects(() => createApi({ fetchImpl }).get('/api/x', { signal: controller.signal }), (error) => error.name === 'AbortError');
    assert.equal(calls.length, 0);
  });
  it('does not leave the timer running after a fast reply', async () => {
    const { fetchImpl } = fakeFetch(json(200, { ok: true }));
    const started = Date.now();
    await createApi({ fetchImpl, timeoutMs: 60_000 }).get('/api/x');
    assert.ok(Date.now() - started < 1000);
  });
  it('does not time out when the timeout is disabled', async () => {
    const { fetchImpl } = fakeFetch(async () => { await new Promise((resolve) => setTimeout(resolve, 40)); return json(200, { slow: true }); });
    assert.deepEqual(await createApi({ fetchImpl, timeoutMs: 0 }).get('/api/x'), { slow: true });
  });
});

describe('createEndpoints', () => {
  const setup = () => {
    const { fetchImpl, calls } = fakeFetch(json(200, {}));
    return { endpoints: createEndpoints(createApi({ fetchImpl })), calls };
  };
  const last = (calls) => ({ method: calls.at(-1).init.method, url: calls.at(-1).url, body: calls.at(-1).init.body === undefined ? undefined : JSON.parse(calls.at(-1).init.body) });

  it('maps auth operations to their routes', async () => {
    const { endpoints, calls } = setup();
    await endpoints.auth.login({ username: 'u', password: 'p' });
    assert.deepEqual(last(calls), { method: 'POST', url: '/api/auth/login', body: { username: 'u', password: 'p' } });
    await endpoints.auth.me();
    assert.deepEqual(last(calls), { method: 'GET', url: '/api/auth/me', body: undefined });
    await endpoints.auth.logout();
    assert.equal(last(calls).url, '/api/auth/logout');
    await endpoints.auth.changePassword({ currentPassword: 'a', newPassword: 'b' });
    assert.deepEqual(last(calls), { method: 'POST', url: '/api/auth/change-password', body: { currentPassword: 'a', newPassword: 'b' } });
  });
  it('maps room operations including the QR routes', async () => {
    const { endpoints, calls } = setup();
    await endpoints.rooms.list();
    assert.equal(last(calls).url, '/api/rooms');
    await endpoints.rooms.update(GUID, { code: 'A' });
    assert.deepEqual(last(calls), { method: 'PUT', url: `/api/rooms/${GUID}`, body: { code: 'A' } });
    await endpoints.rooms.remove(GUID);
    assert.equal(last(calls).method, 'DELETE');
    await endpoints.rooms.regenerateQr(GUID);
    assert.deepEqual([last(calls).method, last(calls).url], ['POST', `/api/rooms/${GUID}/qr`]);
    await endpoints.rooms.deactivateQr(GUID);
    assert.deepEqual([last(calls).method, last(calls).url], ['DELETE', `/api/rooms/${GUID}/qr`]);
  });
  it('builds the QR image URL with an optional cache buster', () => {
    const { endpoints } = setup();
    assert.equal(endpoints.rooms.qrImageUrl(GUID), `/api/rooms/${GUID}/qr.svg`);
    assert.equal(endpoints.rooms.qrImageUrl(GUID, '2026-11-06T10:00:00Z'), `/api/rooms/${GUID}/qr.svg?v=2026-11-06T10%3A00%3A00Z`);
  });
  it('sends check-in with the signature as given and checkout without a body', async () => {
    const { endpoints, calls } = setup();
    await endpoints.checkIn.submit({ qrToken: 't', deviceId: GUID, challengeId: GUID, signature: 'c2ln' });
    assert.deepEqual(last(calls).body, { qrToken: 't', deviceId: GUID, challengeId: GUID, signature: 'c2ln' });
    await endpoints.checkIn.checkOut();
    assert.deepEqual([last(calls).method, last(calls).url, last(calls).body], ['POST', '/api/checkout', undefined]);
  });
  it('maps device operations and filters', async () => {
    const { endpoints, calls } = setup();
    await endpoints.devices.list({ status: 'pending', instructorId: GUID });
    assert.equal(last(calls).url, `/api/devices?status=pending&instructorId=${GUID}`);
    await endpoints.devices.list();
    assert.equal(last(calls).url, '/api/devices');
    await endpoints.devices.approve(GUID);
    assert.equal(last(calls).url, `/api/devices/${GUID}/approve`);
    await endpoints.devices.challenge(GUID);
    assert.equal(last(calls).url, `/api/devices/${GUID}/challenge`);
    await endpoints.devices.enroll({ publicKey: 'a2V5', label: 'Pixel' });
    assert.deepEqual(last(calls).body, { publicKey: 'a2V5', label: 'Pixel' });
  });
  it('maps user operations, sending only the editable fields on update', async () => {
    const { endpoints, calls } = setup();
    await endpoints.users.update(GUID, { fullName: 'A', email: null, isActive: false, permissions: ['x'] });
    assert.deepEqual(last(calls).body, { fullName: 'A', email: null });
    await endpoints.users.setPermissions(GUID, ['VIEW_ROOMS']);
    assert.deepEqual(last(calls), { method: 'PUT', url: `/api/users/${GUID}/permissions`, body: { permissionCodes: ['VIEW_ROOMS'] } });
    await endpoints.users.resetPassword(GUID, 'new-password-1');
    assert.deepEqual(last(calls).body, { newPassword: 'new-password-1' });
    await endpoints.users.deactivate(GUID);
    assert.equal(last(calls).method, 'DELETE');
    await endpoints.users.list('instructor');
    assert.equal(last(calls).url, '/api/users?type=instructor');
  });
  it('maps schedule and report operations', async () => {
    const { endpoints, calls } = setup();
    await endpoints.schedule.list(GUID);
    assert.equal(last(calls).url, `/api/schedule?roomId=${GUID}`);
    await endpoints.schedule.list();
    assert.equal(last(calls).url, '/api/schedule');
    await endpoints.reports.generate({ from: '2026-11-01', to: '2026-11-30' });
    assert.deepEqual(last(calls).body, { from: '2026-11-01', to: '2026-11-30' });
    await endpoints.reports.list(20);
    assert.equal(last(calls).url, '/api/reports?limit=20');
  });
  it('rejects identifiers that could alter the route before sending anything', () => {
    const { endpoints, calls } = setup();
    for (const bad of ['../auth/logout', `${GUID}/approve`, '', 'not-a-guid', null, undefined, 42, `${GUID}?x=1`, `${GUID}\n`]) {
      assert.throws(() => endpoints.rooms.get(bad), TypeError, String(bad));
      assert.throws(() => endpoints.users.deactivate(bad), TypeError, String(bad));
    }
    assert.equal(calls.length, 0);
  });
  it('validates the identifier in query filters too', () => {
    const { endpoints } = setup();
    assert.throws(() => endpoints.schedule.list('x&y=1'), TypeError);
    assert.throws(() => endpoints.devices.list({ instructorId: 'x&y=1' }), TypeError);
  });
});
