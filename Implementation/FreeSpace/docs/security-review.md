# Free Space — security and quality review (step 14)

**Method.** The whole request path (HTTP pipeline → endpoints → application services → domain → SQL / PostgreSQL wire client → browser code)
was read against the **OWASP Top 10:2025** categories (<https://top10.owasp.org/2025/>). Every finding was reproduced by a failing test first,
fixed, and the complete suite was re-run afterwards (counts at the end). UI, backend and API were each reviewed for logic bugs and for the
OWASP categories that apply to them.

## Findings (all fixed and covered by tests)

| ID | OWASP:2025 | Finding | Fix | New tests |
|----|-----------|---------|-----|-----------|
| F-01 | A01 Broken Access Control | A user manager holding only `MANAGE_USERS` could grant themselves or anyone every permission, or reset / deactivate / delete the administrator's account and take it over (vertical privilege escalation). | `UserManagementService`: nobody can grant a permission they do not hold themselves (`RequireMayGrant`), and nobody can manage an account holding a permission they lack (`RequireMayManage`). The two instructor defaults are exempt, they define the account type. Your own account is always yours. | 36 (`UserManagementEscalationTests`) |
| F-02 | A01 / A07 | The live board stream (SSE) authenticated only when it opened: logout, password change, deactivation, permission removal and token expiry did not end it. | The stream re-authenticates every `FreeSpace:LiveStreamRecheckSeconds` (default 15, 1–300), on every heartbeat and before any event is written; a failed check closes it. | 16 (`StreamSessionRecheckTests` 8, `SettingsLiveStreamTests` 8) |
| F-03 | A04 Cryptographic Failures | `FreeSpace:PasswordIterations` defaulted to 210 000 (the SHA-512 figure) while the hash is PBKDF2-HMAC-SHA256 (OWASP: ≥ 600 000). | Web default is now `PasswordHash.DefaultIterations` (600 000). | 5 |
| F-04 | A07 Authentication Failures | Sign-in lockout was keyed by username alone: anyone could keep the administrator locked out with five bad passwords every 15 minutes. | Lock is per *client address + username* (5 failures / 15 min). A second, account-wide ceiling (`FreeSpace:AccountLockoutFailures`, default 50, 10–10 000) stops distributed guessing and locks for only 5 minutes. A successful sign-in resets only the client's own count. Address comes from the forwarded-headers middleware, so it is spoofable only when `TrustForwardedHeaders` is on. | 35 (service 10, web 15, settings 10) |
| F-05 | A09 Logging & Alerting Failures | No security events were logged. | `AuditLog` (category `FreeSpace.Audit`) + `AuditMiddleware`: sign-in success / failure / lock-out, every 401 / 403 / 429 on `/api`, and every successful state-changing request with actor and target. Usernames are sanitised (control, format and line-separator characters replaced, 64-character cap) so they cannot forge log lines; passwords, tokens and cookies are never logged. | 19 (+ 6 for the `DoesNotContain` assertion added to TestKit) |
| F-06 | A02 Security Misconfiguration | Database connections defaulted to plain text even for a remote server. | `Ssl Mode` now defaults to `Require` for every non-loopback host and `Disable` only for `localhost` / 127.0.0.0/8 / ::1. An explicit `Ssl Mode=Disable` is still honoured (operator's decision). | 16 |
| F-07 | A02 Security Misconfiguration | `AllowedHosts: "*"` (or nothing) was accepted in production. | Startup fails outside Development unless `AllowedHosts` names the site's hostnames (`*`, `*:port` and empty are refused). The default `appsettings.json` ships it empty on purpose. | 21 |

## Reviewed and found sound

| OWASP:2025 | What was checked | Result |
|-----------|-----------------|--------|
| A01 | Every `/api` endpoint requires a session or an explicit permission; permissions are re-read from the database on every request, so a revoked right takes effect immediately. CSRF: `X-Requested-With` header required on unsafe methods and `Origin` must match `Host`, on top of a `SameSite=Strict` cookie. | Sound |
| A02 | CSP is `default-src 'self'` with `frame-ancestors 'none'`, `object-src 'none'`, `base-uri 'none'`; `nosniff`, `no-referrer`, HSTS on HTTPS. Errors are RFC 9457 problem details with no stack traces. | Sound |
| A03 | No NuGet or npm package is referenced by the product. The only dependencies are the .NET SDK and the in-house TestKit; the JS client uses no third-party code at runtime. | Sound (and a reason the PostgreSQL client is hand-written, see README) |
| A04 | PBKDF2-HMAC-SHA256, 600 000 iterations, per-user random salt, constant-time comparison; session tokens are HMAC-SHA256 signed and compared in constant time; QR tokens use `FixedTimeEquals`; device sign-ins verify a public-key signature over a one-time challenge. | Sound after F-03 |
| A05 | All SQL uses the extended protocol with bound parameters (no string-built SQL); the client never uses `innerHTML`, the DOM helper refuses `on*`, `style` and `innerHTML` props. | Sound |
| A06 | Account lock, device cap (5 live per instructor), one open session per instructor, last user-manager protection, soft deletes keep history valid. | Sound; races in *Known limitations* |
| A07 | Cookie `HttpOnly; SameSite=Strict; Secure` (configurable for plain-HTTP development), generic credential errors, equal work for unknown usernames, token revocation on logout / password change / deactivation. | Sound after F-02 / F-04 |
| A08 | Session tokens and QR codes carry an HMAC; the SCRAM server signature is verified when talking to PostgreSQL; migrations are applied from embedded SQL, not from a path. | Sound |
| A10 | Unhandled exceptions become a generic 500 problem document; the live-stream re-check fails closed on any error; request bodies are capped at 64 KiB. | Sound |

## Known limitations (documented, not fixed)

* **Single instance only.** The login throttle and the token-revocation list live in memory: a restart forgets lockouts and revocations (tokens still expire on their own), and several instances do not share them. The throttle table is capped (10 000 entries); once full, new keys are not tracked (fail-open, bounded by the per-IP rate limit).
* **Rate limiting uses the direct peer address** unless `TrustForwardedHeaders` is set; behind a reverse proxy set it, otherwise every user shares one bucket.
* **Static QR code.** A photo of the door sign plus an *approved* device allows a check-in from elsewhere; this is inherent to a QR-only design. The signature is bound to the device's private key, so the photo alone is useless without an approved phone.
* **Races without cross-row transactions:** schedule overlap, removing the last `MANAGE_USERS` holder concurrently, and multi-repository operations (e.g. delete user = deactivate + check out + revoke devices) are not atomic.
* **No `LISTEN/NOTIFY` consumer:** the live board is fed by in-process events.
* **`reset-admin` needs no password.** It acts on the database with the saved credentials, so it is available to anyone who can run the program on the server and read `freespace.local.json`; that person could already read and change the data directly. It does not end sessions already open in a running site, because the list of ended sessions lives in that process's memory; they expire after 8 hours, or at once when `setup --force` replaces the signing key. It is not reachable over the network.
* **Local-network mode uses a self-signed certificate.** It gives encryption and the secure context phones need, but not identity: a device that clicks through the warning cannot tell this site from an impostor on the same Wi-Fi. Acceptable for a demo on a trusted network; for real use put a certificate from a recognised authority in front (see chapter 8.3). The certificate and `freespace.local.json` (database password, signing key, first administrator password) are plain files, protected only by file permissions (owner-only on Linux/macOS; the user's normal folder rights on Windows); both are git-ignored.
* **Development secrets.** The sandbox database role `freespace_app` / `freespace-sandbox-pw` is a throw-away credential for this build environment. It must not be used in production.

## Re-test after all fixes

| Suite | Result |
|-------|--------|
| Domain | 1 021 / 1 021 |
| Application | 694 / 694 |
| Infrastructure (real PostgreSQL 18.6) | 824 / 824 |
| Web (real server + database) | 689 / 689 |
| TestKit | 160 / 160 |
| Client unit (Node) | 518 / 518 |
| Browser journey (Chromium, 23 steps) | 23 / 23 |
| Browser layout (4 viewports) | 25 / 25 |

Every .NET group has between 5 and 10 cases per tested method (`tools/check_test_counts.py`, 0 problems; `tools/check_js_test_counts.py`, 0 problems).
Class-diagram conformance (`tools/check_diagram_conformance.py`): 0 unexplained members, 5 documented relocations. Schema conformance:
tables, columns, constraints, check definitions and triggers of migration 0001 are identical to `schema.sql` except `uuidv7()` defaults,
the occupant columns added to `v_room_status`, and a case-insensitive unique index on the room code. Performance (60 rooms, 50 clients):
sign-in p50 153 ms at 600 000 iterations, room list 725 req/s (p95 101 ms), health 5 284 req/s, 0 failures, 200 concurrent live streams.
