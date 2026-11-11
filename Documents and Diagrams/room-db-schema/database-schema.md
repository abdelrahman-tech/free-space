# Room Availability System — Relational Database Schema

Target: **PostgreSQL 13+** (tested on 16.15). Derived from the UML domain class diagram (`class-diagram-domain.png`, with public-key device verification).
Files: `schema.sql` (DDL, triggers, views, seed) · `schema_test.sql` (26 behavioural tests) · `schema-erd.png` (this ERD) · `erd.mmd` + `gen_erd.py` (ERD generated from the live catalog).

## ER diagram

![ERD](schema-erd.png)

Notation: `||` exactly one, `o|` zero or one, `o{` zero or many; solid line = identifying (child PK contains the FK), dashed = non-identifying.

## 1. Class → table mapping rules

| UML construct | Relational mapping | Applied to |
|---|---|---|
| Class | One table; `«abstract»` classes are still tables (they hold shared columns) | all 14 classes |
| Enumeration | Native `ENUM` type | `RoomStatus`, `CheckOutType`, `DeviceStatus`, `InstructorTitle`; discriminators `user_type`, `room_type` |
| Inheritance ◁ | **Class-table inheritance**: subtype PK = FK to supertype, plus a discriminator column. The composite FK `(id, type) → super(id, type)` with `CHECK (type = 'X')` makes it impossible for one user to be both `INSTRUCTOR` and `ADMIN`, or a lab to also be a lecture hall | `users` ◁ `instructors`, `admins`; `rooms` ◁ `lecture_halls`, `labs` |
| Composition ◆ | `NOT NULL` FK, `ON DELETE CASCADE` | `devices`→`instructors`, `qr_codes`→`rooms` (also `UNIQUE`, 1:1), `usage_report_entries`→`usage_reports`, `scan_challenges`→`devices` |
| Aggregation ◇ | FK (or junction table), `ON DELETE RESTRICT` — part outlives the whole | `user_permissions` (M:N), `schedule_slots`→`rooms` |
| Association → | FK on the "many" side, `ON DELETE RESTRICT` | `occupancy_sessions`→`instructors`/`rooms`/`devices`, `usage_report_entries`→`rooms` |
| M:N (0..*–0..*) | Junction table, composite PK | `user_permissions` |
| Derived / transient | Not stored or stored as a view | `Room.getCurrentSession()` → `v_room_status`; scheduled-vs-actual → `v_usage_scheduled_vs_actual` |

Type mapping: `UUID→uuid`, `String→varchar/text`, `Boolean→boolean`, `Integer→integer/smallint`, `Long→bigint`, `DateTime→timestamptz`, `Date→date`, `Time→time`, `DayOfWeek→smallint (ISO 1–7)`.

## 2. Tables

| Table | PK | Notable columns / constraints |
|---|---|---|
| `users` | `user_id` | `user_type`; `lower(username)` unique (UC-7 alt 2a); `password_hash` (NFR-2); `is_active` (soft delete); `UNIQUE (user_id, user_type)` |
| `instructors` | `user_id` (FK) | `employee_id` unique, `title` enum, `department` |
| `admins` | `user_id` (FK) | `office` |
| `permissions` | `permission_id` | `code` unique; seeded with 6 codes |
| `user_permissions` | `(user_id, permission_id)` | M:N junction |
| `devices` | `device_id` | `instructor_id`, `public_key`, `key_algorithm`, `key_fingerprint` (unique, hex SHA-256), `attestation_verified`, `status`, `approved_at`; `CHECK`: `approved_at` set iff `APPROVED` (or `REVOKED`); `UNIQUE (device_id, instructor_id)` |
| `scan_challenges` | `challenge_id` | `device_id`, `nonce` (unique, ≥ 16 bytes), `expires_at > issued_at`, `consumed` |
| `rooms` | `room_id` | `room_type`, `code` unique, `capacity > 0`, `status`, `default_duration_minutes` (1–480), `version` (optimistic lock) |
| `lecture_halls` / `labs` | `room_id` (FK) | `is_amphitheater` / `lab_type` |
| `qr_codes` | `qr_id` | `room_id` **unique** (1:1), `token` unique, `payload`, `is_active` |
| `schedule_slots` | `slot_id` | `room_id`, ISO `day_of_week`, `end_time > start_time`, `effective_to >= effective_from` |
| `occupancy_sessions` | `session_id` | `room_id`, `instructor_id`, `device_id`, `check_in_time`, `expected_end_time`, `check_out_time`, `check_out_type` |
| `usage_reports` | `report_id` | `period_start`, `period_end` |
| `usage_report_entries` | `(report_id, room_id, entry_date)` | `scheduled_minutes`, `actual_minutes` (both ≥ 0); no surrogate key — an entry has no identity of its own |

## 3. Invariants enforced by the database

| Invariant | Mechanism | Use case |
|---|---|---|
| A room cannot be claimed twice | partial unique index `ux_session_active_room (room_id) WHERE check_out_time IS NULL` — the insert fails with `unique_violation` (`23505`) → "room already occupied" | UC-3 alt 3a; closes the check-in race without relying on application locking |
| An instructor is in at most one room | partial unique index on `instructor_id` where active | `Instructor.getActiveSession()` is single-valued |
| The scanning device belongs to the checking-in instructor | composite FK `(device_id, instructor_id) → devices(device_id, instructor_id)` | UC-3 / UC-6 |
| A session is either open or fully closed | `CHECK ((check_out_time IS NULL) = (check_out_type IS NULL))` | UC-4, UC-5 |
| `rooms.status` always matches the active session | trigger `trg_sessions_sync_room_status` updates `status`, bumps `version`, and fires `pg_notify('room_status_changed', room_id)` | FR-2, NFR-1 (feeds `RoomStatusPublisher`) |
| Auto-checkout is idempotent and accurate | `fn_auto_checkout(now)` closes only `check_out_time IS NULL AND expected_end_time <= now`, setting `check_out_time = expected_end_time` | UC-5, NFR-5, FR-9 |
| Same public key cannot be enrolled twice | `UNIQUE (key_fingerprint)` | UC-8 |
| Challenges are strong and short-lived | `octet_length(nonce) >= 16`, `expires_at > issued_at` | UC-6 |
| History is never lost to a hard delete | `RESTRICT` from sessions to rooms/instructors/devices; deactivate users with `is_active = false` | FR-9 |
| One QR code per room | `UNIQUE (room_id)` | UC-9 |

**Not enforceable in SQL alone** (application / transaction responsibility): signature verification (`Verify(public_key, H(nonce ‖ qrToken ‖ device_id), σ)`), "every room has a QR code" (insert both in one transaction), purging expired `scan_challenges`, and the "No available rooms / No data" messages.

## 4. Views

| View | Purpose |
|---|---|
| `v_room_status` | UC-2: every room with status, current occupant and `occupied_until` |
| `v_usage_scheduled_vs_actual` | UC-10 / FR-9: per room per day — scheduled minutes (expanded from `schedule_slots` by ISO weekday within the effective range), actual minutes (closed sessions, dated in `Africa/Cairo`), and variance. A full outer join keeps both *scheduled-but-unused* and *used-but-unscheduled* days. `usage_reports` / `usage_report_entries` can persist a snapshot of it. |

## 5. Check-in transaction (UC-3 including UC-6)

```sql
-- 1. Burn the challenge (single use). Commit this statement on its own, so a failed
--    signature attempt also consumes the nonce.
UPDATE scan_challenges SET consumed = true
 WHERE challenge_id = :cid AND device_id = :did AND NOT consumed AND expires_at >= now()
RETURNING nonce;                                  -- 0 rows => expired / replayed => reject

-- 2. Application: load devices.public_key (status = 'APPROVED', instructor_id = :uid)
--    and verify the signature over H(nonce || qr_token || device_id). Reject on failure.

-- 3. Claim the room. unique_violation (23505) => UC-3 alt 3a, nothing changes.
INSERT INTO occupancy_sessions (room_id, instructor_id, device_id, expected_end_time)
SELECT q.room_id, :uid, :did, now() + make_interval(mins => r.default_duration_minutes)
  FROM qr_codes q JOIN rooms r USING (room_id)
 WHERE q.token = :qr_token AND q.is_active;       -- trigger sets rooms.status = 'OCCUPIED'

-- Check-out (UC-4)
UPDATE occupancy_sessions SET check_out_time = now(), check_out_type = 'MANUAL'
 WHERE instructor_id = :uid AND check_out_time IS NULL;      -- trigger frees the room

-- Auto-checkout (UC-5), run by the scheduler every N seconds
SELECT fn_auto_checkout();
```

## 6. Design decisions

- **Class-table inheritance** (not single-table) keeps subtype columns `NOT NULL`-able and lets FKs target the exact subtype (`devices` → `instructors`, never an admin).
- **`rooms.status` is denormalised** for O(1) reads (NFR-1), but only the trigger writes it; the unique index is the real source of truth for occupancy.
- **Timestamps are `timestamptz`**; report days use the campus time zone `Africa/Cairo` (edit in the view if the deployment differs).
- **`usage_reports*` are kept** because they are in the class diagram, but the view makes them optional.
- **No overlap constraint on `schedule_slots`**; add a `btree_gist` exclusion constraint if double-booking a room must be rejected.
- **No FK from `scan_challenges` to users**; the owner is reachable through `devices.instructor_id`.

## 7. Verification

`schema.sql` was loaded into a fresh PostgreSQL 16 database without errors (15 tables, 2 views, 2 functions, 1 trigger on INSERT/UPDATE). `schema_test.sql` runs **26 tests, all passing**, inside a rolled-back transaction: check-in/out status via trigger, double claim and double-room rejection, foreign-device rejection, auto-checkout (only expired, idempotent, closed at expected end), discriminator integrity, case-insensitive usernames, duplicate public key, nonce strength, single-use challenge consumption, QR 1:1, cascades (user → instructor/devices, report → entries), `RESTRICT` on history, and the scheduled-vs-actual view (including unscheduled use).

```bash
createdb roomdb && psql -v ON_ERROR_STOP=1 -d roomdb -f schema.sql
psql -d roomdb -f schema_test.sql          # expect: passed 26 | failed 0
```
