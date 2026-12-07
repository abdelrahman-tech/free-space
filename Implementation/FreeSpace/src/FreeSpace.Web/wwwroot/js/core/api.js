// Thin, dependency-free client for the Free Space JSON API.
// Every request is same-origin, carries the CSRF marker header the server requires, and failures surface as ApiError.

const JSON_CONTENT_TYPE = /\bjson\b/i;
const IDENTIFIER = /^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/;
const DEFAULT_TIMEOUT_MS = 20_000;

export const REQUEST_MARKER_HEADER = 'X-Requested-With';
export const REQUEST_MARKER_VALUE = 'FreeSpace';

function defaultMessage(status) {
  if (status === 0) return 'Cannot reach the server. Check your connection and try again.';
  if (status === 401) return 'Your session has ended. Sign in again.';
  if (status === 403) return 'You do not have permission to do that.';
  if (status === 404) return 'That item no longer exists.';
  if (status === 409) return 'That conflicts with the current state. Refresh and try again.';
  if (status === 429) return 'Too many attempts. Wait a moment and try again.';
  if (status >= 500) return 'The server had a problem. Try again shortly.';
  return 'The request could not be completed.';
}

export class ApiError extends Error {
  /**
   * @param {{status?: number, title?: string, detail?: string, code?: string | null, fieldErrors?: Record<string, string>,
   *          retryAfterSeconds?: number | null, traceId?: string | null, cause?: unknown}} [details]
   */
  constructor({ status = 0, title = '', detail = '', code = null, fieldErrors = {}, retryAfterSeconds = null, traceId = null, cause } = {}) {
    super(detail || title || defaultMessage(status), cause === undefined ? undefined : { cause });
    this.name = 'ApiError';
    this.status = status;
    this.title = title;
    this.code = code;
    this.fieldErrors = fieldErrors;
    this.retryAfterSeconds = retryAfterSeconds;
    this.traceId = traceId;
  }

  get isNetworkFailure() { return this.status === 0; }

  get isUnauthorized() { return this.status === 401; }

  get isForbidden() { return this.status === 403; }

  get isNotFound() { return this.status === 404; }

  get isRoomOccupied() { return this.status === 409 && this.code === 'ROOM_OCCUPIED'; }

  get isRateLimited() { return this.status === 429; }

  get isServerFault() { return this.status >= 500; }
}

const asText = (value) => (typeof value === 'string' ? value : '');

function flattenFieldErrors(errors) {
  const flat = {};
  if (errors === null || typeof errors !== 'object' || Array.isArray(errors)) return flat;
  for (const [field, messages] of Object.entries(errors)) {
    const first = Array.isArray(messages) ? messages.find((candidate) => typeof candidate === 'string' && candidate) : messages;
    if (typeof first === 'string' && first) flat[field] = first;
  }
  return flat;
}

function parseRetryAfter(headers) {
  const raw = headers?.get?.('Retry-After');
  if (raw === null || raw === undefined || !/^\d{1,6}$/.test(raw.trim())) return null;
  return Number(raw.trim());
}

function problemFrom(response, text) {
  let body = null;
  if (JSON_CONTENT_TYPE.test(response.headers?.get?.('Content-Type') ?? '')) {
    try { body = JSON.parse(text); } catch { body = null; }
  }
  const problem = body !== null && typeof body === 'object' && !Array.isArray(body) ? body : {};
  return new ApiError({
    status: response.status,
    title: asText(problem.title),
    detail: asText(problem.detail),
    code: asText(problem.code) || null,
    fieldErrors: flattenFieldErrors(problem.errors),
    retryAfterSeconds: parseRetryAfter(response.headers),
    traceId: asText(problem.traceId) || null,
  });
}

function assertSitePath(path) {
  const acceptable = typeof path === 'string' && path.startsWith('/') && !path.startsWith('//') && !path.includes('\\') && !/\p{Cc}/u.test(path);
  if (!acceptable) throw new TypeError('API paths must be site-relative and start with a single "/".');
}

function queryString(query) {
  if (!query) return '';
  const params = new URLSearchParams();
  for (const [key, value] of Object.entries(query)) {
    if (value === null || value === undefined || value === '') continue;
    params.append(key, String(value));
  }
  const text = params.toString();
  return text ? `?${text}` : '';
}

/**
 * @param {{fetchImpl?: typeof fetch, baseUrl?: string, onUnauthorized?: (error: ApiError) => void, timeoutMs?: number}} [options]
 */
export function createApi({ fetchImpl, baseUrl = '', onUnauthorized = () => {}, timeoutMs = DEFAULT_TIMEOUT_MS } = {}) {
  const send = fetchImpl ?? ((...args) => globalThis.fetch(...args));

  /**
   * @param {string} method
   * @param {string} path
   * @param {{body?: unknown, query?: Record<string, unknown>, signal?: AbortSignal, responseType?: 'json' | 'text', handleUnauthorized?: boolean}} [options]
   */
  async function request(method, path, { body, query, signal, responseType = 'json', handleUnauthorized = true } = {}) {
    assertSitePath(path);
    if (signal?.aborted) throw signal.reason ?? new DOMException('The request was cancelled.', 'AbortError');

    const headers = { Accept: 'application/json, application/problem+json', [REQUEST_MARKER_HEADER]: REQUEST_MARKER_VALUE };
    const controller = new AbortController();
    const init = { method, headers, credentials: 'same-origin', cache: 'no-store', signal: controller.signal };
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json';
      init.body = JSON.stringify(body);
    }

    let timedOut = false;
    const forwardAbort = () => controller.abort(signal.reason);
    signal?.addEventListener('abort', forwardAbort, { once: true });
    const timer = timeoutMs > 0 ? setTimeout(() => { timedOut = true; controller.abort(); }, timeoutMs) : null;

    let response;
    let text;
    try {
      try {
        response = await send(`${baseUrl}${path}${queryString(query)}`, init);
        text = await response.text();
      } catch (error) {
        if (timedOut) throw new ApiError({ status: 0, code: 'TIMEOUT', detail: 'The server took too long to answer. Try again.', cause: error });
        if (signal?.aborted) throw error;
        throw new ApiError({ status: 0, code: 'NETWORK', cause: error });
      }
    } finally {
      if (timer !== null) clearTimeout(timer);
      signal?.removeEventListener('abort', forwardAbort);
    }

    if (!response.ok) {
      const failure = problemFrom(response, text);
      if (failure.status === 401 && handleUnauthorized) {
        try { onUnauthorized(failure); } catch { /* a faulty handler must not hide the real error */ }
      }
      throw failure;
    }
    if (responseType === 'text') return text;
    if (response.status === 204 || text === '') return null;
    try {
      return JSON.parse(text);
    } catch (error) {
      throw new ApiError({ status: response.status, code: 'BAD_RESPONSE', detail: 'The server sent a reply this page could not read.', cause: error });
    }
  }

  return {
    request,
    get: (path, options) => request('GET', path, options),
    post: (path, body, options) => request('POST', path, { ...options, body }),
    put: (path, body, options) => request('PUT', path, { ...options, body }),
    delete: (path, options) => request('DELETE', path, options),
  };
}

/** Guards identifiers before they are placed in a URL, so a crafted value can never change the route. */
function id(value) {
  if (typeof value !== 'string' || !IDENTIFIER.test(value)) throw new TypeError('Expected a GUID identifier.');
  return value;
}

/** One method per API operation, so pages never build URLs by hand. */
export function createEndpoints(api) {
  return {
    auth: {
      login: ({ username, password }) => api.post('/api/auth/login', { username, password }, { handleUnauthorized: false }),
      logout: () => api.post('/api/auth/logout'),
      me: () => api.get('/api/auth/me'),
      changePassword: ({ currentPassword, newPassword }) => api.post('/api/auth/change-password', { currentPassword, newPassword }),
    },
    rooms: {
      list: (options) => api.get('/api/rooms', options),
      available: (options) => api.get('/api/rooms/available', options),
      get: (roomId) => api.get(`/api/rooms/${id(roomId)}`),
      create: (room) => api.post('/api/rooms', room),
      update: (roomId, room) => api.put(`/api/rooms/${id(roomId)}`, room),
      remove: (roomId) => api.delete(`/api/rooms/${id(roomId)}`),
      regenerateQr: (roomId) => api.post(`/api/rooms/${id(roomId)}/qr`),
      deactivateQr: (roomId) => api.delete(`/api/rooms/${id(roomId)}/qr`),
      qrImageUrl: (roomId, cacheBuster) => `/api/rooms/${id(roomId)}/qr.svg${cacheBuster ? `?v=${encodeURIComponent(cacheBuster)}` : ''}`,
    },
    schedule: {
      list: (roomId) => api.get('/api/schedule', { query: { roomId: roomId ? id(roomId) : undefined } }),
      create: (slot) => api.post('/api/schedule', slot),
      remove: (slotId) => api.delete(`/api/schedule/${id(slotId)}`),
    },
    checkIn: {
      submit: ({ qrToken, deviceId, challengeId, signature }) => api.post('/api/checkin', { qrToken, deviceId, challengeId, signature }),
      current: () => api.get('/api/checkin/current'),
      checkOut: () => api.post('/api/checkout'),
    },
    devices: {
      mine: () => api.get('/api/devices/mine'),
      list: ({ status, instructorId } = {}) => api.get('/api/devices', { query: { status, instructorId: instructorId ? id(instructorId) : undefined } }),
      enroll: ({ publicKey, label }) => api.post('/api/devices', { publicKey, label }),
      approve: (deviceId) => api.post(`/api/devices/${id(deviceId)}/approve`),
      revoke: (deviceId) => api.post(`/api/devices/${id(deviceId)}/revoke`),
      challenge: (deviceId) => api.post(`/api/devices/${id(deviceId)}/challenge`),
    },
    users: {
      list: (type) => api.get('/api/users', { query: { type } }),
      get: (userId) => api.get(`/api/users/${id(userId)}`),
      create: (user) => api.post('/api/users', user),
      update: (userId, { fullName, email }) => api.put(`/api/users/${id(userId)}`, { fullName, email }),
      setPermissions: (userId, permissionCodes) => api.put(`/api/users/${id(userId)}/permissions`, { permissionCodes }),
      deactivate: (userId) => api.delete(`/api/users/${id(userId)}`),
      activate: (userId) => api.post(`/api/users/${id(userId)}/activate`),
      resetPassword: (userId, newPassword) => api.post(`/api/users/${id(userId)}/reset-password`, { newPassword }),
      permissions: () => api.get('/api/permissions'),
    },
    reports: {
      generate: ({ from, to }) => api.post('/api/reports', { from, to }),
      list: (limit) => api.get('/api/reports', { query: { limit } }),
      get: (reportId) => api.get(`/api/reports/${id(reportId)}`),
    },
  };
}
