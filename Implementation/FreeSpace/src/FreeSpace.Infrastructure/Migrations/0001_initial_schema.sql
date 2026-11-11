-- =====================================================================
-- Free Space — migration 0001: initial relational schema (PostgreSQL 18)
-- Applied by FreeSpace.Infrastructure.Persistence.Migrator inside one transaction,
-- so this file deliberately contains no BEGIN/COMMIT.
-- Differences from the design-time schema.sql:
--   * primary keys default to uuidv7() (PostgreSQL 18): time-ordered keys keep B-tree inserts local;
--   * rooms.code is unique case-insensitively (the application treats H101 and h101 as the same room);
--   * v_room_status also exposes the occupant's name/title and the check-in time (read model of UC-2).
-- =====================================================================

-- ---------------------------------------------------------------------
-- Enumerations
-- ---------------------------------------------------------------------
CREATE TYPE user_type        AS ENUM ('INSTRUCTOR', 'ADMIN');                 -- discriminator
CREATE TYPE room_type        AS ENUM ('LECTURE_HALL', 'LAB');                 -- discriminator
CREATE TYPE instructor_title AS ENUM ('DOCTOR', 'TEACHING_ASSISTANT');
CREATE TYPE room_status      AS ENUM ('AVAILABLE', 'OCCUPIED');
CREATE TYPE device_status    AS ENUM ('PENDING', 'APPROVED', 'REVOKED');
CREATE TYPE check_out_type   AS ENUM ('MANUAL', 'AUTO');

-- ---------------------------------------------------------------------
-- Users  (User ◁ Instructor, Admin)
-- ---------------------------------------------------------------------
CREATE TABLE users (
    user_id        uuid         PRIMARY KEY DEFAULT uuidv7(),
    user_type      user_type    NOT NULL,
    username       varchar(64)  NOT NULL,
    password_hash  text         NOT NULL,                 -- NFR-2: never plaintext
    full_name      varchar(150) NOT NULL,
    email          varchar(254),
    is_active      boolean      NOT NULL DEFAULT true,    -- soft delete
    created_at     timestamptz  NOT NULL DEFAULT now(),
    CONSTRAINT uq_users_id_type UNIQUE (user_id, user_type),   -- target of subtype FKs
    CONSTRAINT ck_users_username CHECK (username ~ '^[A-Za-z0-9._-]{3,64}$')
);
CREATE UNIQUE INDEX ux_users_username_ci ON users (lower(username));   -- UC-7 alt 2a
CREATE UNIQUE INDEX ux_users_email_ci    ON users (lower(email)) WHERE email IS NOT NULL;

CREATE TABLE instructors (
    user_id     uuid             PRIMARY KEY,
    user_type   user_type        NOT NULL DEFAULT 'INSTRUCTOR' CHECK (user_type = 'INSTRUCTOR'),
    employee_id varchar(32)      NOT NULL UNIQUE,
    title       instructor_title NOT NULL,
    department  varchar(100),
    CONSTRAINT fk_instructors_user FOREIGN KEY (user_id, user_type)
        REFERENCES users (user_id, user_type) ON DELETE CASCADE
);

CREATE TABLE admins (
    user_id   uuid      PRIMARY KEY,
    user_type user_type NOT NULL DEFAULT 'ADMIN' CHECK (user_type = 'ADMIN'),
    office    varchar(100),                                   -- e.g. Student Affairs
    CONSTRAINT fk_admins_user FOREIGN KEY (user_id, user_type)
        REFERENCES users (user_id, user_type) ON DELETE CASCADE
);

-- ---------------------------------------------------------------------
-- Permissions  (User ◇— Permission, many-to-many)
-- ---------------------------------------------------------------------
CREATE TABLE permissions (
    permission_id smallint    GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code          varchar(50) NOT NULL UNIQUE,
    description   varchar(255)
);

CREATE TABLE user_permissions (
    user_id       uuid     NOT NULL REFERENCES users (user_id)             ON DELETE CASCADE,
    permission_id smallint NOT NULL REFERENCES permissions (permission_id) ON DELETE RESTRICT,
    PRIMARY KEY (user_id, permission_id)
);
CREATE INDEX ix_user_permissions_perm ON user_permissions (permission_id);

-- ---------------------------------------------------------------------
-- Devices  (Instructor ◆— Device) — public-key device verification
-- ---------------------------------------------------------------------
CREATE TABLE devices (
    device_id            uuid          PRIMARY KEY DEFAULT uuidv7(),
    instructor_id        uuid          NOT NULL REFERENCES instructors (user_id) ON DELETE CASCADE,
    label                varchar(100),
    public_key           text          NOT NULL,                  -- SPKI/COSE, base64
    key_algorithm        varchar(32)   NOT NULL,                  -- e.g. ECDSA_P256
    key_fingerprint      char(64)      NOT NULL UNIQUE,           -- hex SHA-256 of public_key
    attestation_verified boolean       NOT NULL DEFAULT false,
    status               device_status NOT NULL DEFAULT 'PENDING',
    enrolled_at          timestamptz   NOT NULL DEFAULT now(),
    approved_at          timestamptz,
    CONSTRAINT uq_devices_id_owner UNIQUE (device_id, instructor_id),  -- target of session FK
    CONSTRAINT ck_devices_approved_at CHECK ((status = 'APPROVED') = (approved_at IS NOT NULL)
                                             OR status = 'REVOKED'),
    CONSTRAINT ck_devices_fp CHECK (key_fingerprint ~ '^[0-9a-f]{64}$')
);
CREATE INDEX ix_devices_instructor ON devices (instructor_id);

-- Transient: single-use nonces for the challenge–response scan (UC-6)
CREATE TABLE scan_challenges (
    challenge_id uuid        PRIMARY KEY DEFAULT uuidv7(),
    device_id    uuid        NOT NULL REFERENCES devices (device_id) ON DELETE CASCADE,
    nonce        bytea       NOT NULL UNIQUE,
    issued_at    timestamptz NOT NULL DEFAULT now(),
    expires_at   timestamptz NOT NULL,
    consumed     boolean     NOT NULL DEFAULT false,
    CONSTRAINT ck_challenge_ttl   CHECK (expires_at > issued_at),
    CONSTRAINT ck_challenge_nonce CHECK (octet_length(nonce) >= 16)      -- >= 128 bit
);
CREATE INDEX ix_scan_challenges_device  ON scan_challenges (device_id);
CREATE INDEX ix_scan_challenges_expires ON scan_challenges (expires_at); -- purge job

-- ---------------------------------------------------------------------
-- Rooms  (Room ◁ LectureHall, Lab)
-- ---------------------------------------------------------------------
CREATE TABLE rooms (
    room_id                  uuid        PRIMARY KEY DEFAULT uuidv7(),
    room_type                room_type   NOT NULL,
    code                     varchar(32) NOT NULL,
    building                 varchar(64) NOT NULL,
    floor                    smallint    NOT NULL,
    capacity                 integer     NOT NULL CHECK (capacity > 0),
    status                   room_status NOT NULL DEFAULT 'AVAILABLE',  -- maintained by trigger
    default_duration_minutes integer     NOT NULL DEFAULT 60
                                         CHECK (default_duration_minutes BETWEEN 1 AND 480),
    version                  bigint      NOT NULL DEFAULT 0,            -- optimistic lock
    CONSTRAINT uq_rooms_id_type UNIQUE (room_id, room_type)
);

-- Room codes are compared case-insensitively everywhere in the application (H101 = h101), so the database enforces the same rule.
CREATE UNIQUE INDEX ux_rooms_code_ci ON rooms (lower(code));

CREATE TABLE lecture_halls (
    room_id        uuid      PRIMARY KEY,
    room_type      room_type NOT NULL DEFAULT 'LECTURE_HALL' CHECK (room_type = 'LECTURE_HALL'),
    is_amphitheater boolean  NOT NULL DEFAULT false,
    CONSTRAINT fk_lecture_halls_room FOREIGN KEY (room_id, room_type)
        REFERENCES rooms (room_id, room_type) ON DELETE CASCADE
);

CREATE TABLE labs (
    room_id   uuid      PRIMARY KEY,
    room_type room_type NOT NULL DEFAULT 'LAB' CHECK (room_type = 'LAB'),
    lab_type  varchar(64),
    CONSTRAINT fk_labs_room FOREIGN KEY (room_id, room_type)
        REFERENCES rooms (room_id, room_type) ON DELETE CASCADE
);

-- Room ◆— QRCode (1:1): UNIQUE FK, generated with the room (UC-9)
CREATE TABLE qr_codes (
    qr_id        uuid        PRIMARY KEY DEFAULT uuidv7(),
    room_id      uuid        NOT NULL UNIQUE REFERENCES rooms (room_id) ON DELETE CASCADE,
    token        varchar(64) NOT NULL UNIQUE,            -- opaque, random
    payload      text        NOT NULL,                   -- URL encoded in the QR image
    generated_at timestamptz NOT NULL DEFAULT now(),
    is_active    boolean     NOT NULL DEFAULT true
);

-- Room ◇— ScheduleSlot (aggregation: slot is reassignable, not owned)
CREATE TABLE schedule_slots (
    slot_id        uuid        PRIMARY KEY DEFAULT uuidv7(),
    room_id        uuid        NOT NULL REFERENCES rooms (room_id) ON DELETE RESTRICT,
    day_of_week    smallint    NOT NULL CHECK (day_of_week BETWEEN 1 AND 7),   -- ISO: 1 = Monday
    start_time     time        NOT NULL,
    end_time       time        NOT NULL,
    course_code    varchar(32),
    effective_from date        NOT NULL,
    effective_to   date        NOT NULL,
    CONSTRAINT ck_slot_time  CHECK (end_time > start_time),
    CONSTRAINT ck_slot_dates CHECK (effective_to >= effective_from)
);
CREATE INDEX ix_schedule_slots_room_dow ON schedule_slots (room_id, day_of_week);

-- ---------------------------------------------------------------------
-- OccupancySession  (association class between Instructor, Room, Device)
-- ---------------------------------------------------------------------
CREATE TABLE occupancy_sessions (
    session_id        uuid           PRIMARY KEY DEFAULT uuidv7(),
    room_id           uuid           NOT NULL REFERENCES rooms (room_id)           ON DELETE RESTRICT,
    instructor_id     uuid           NOT NULL REFERENCES instructors (user_id)     ON DELETE RESTRICT,
    device_id         uuid           NOT NULL,
    check_in_time     timestamptz    NOT NULL DEFAULT now(),
    expected_end_time timestamptz    NOT NULL,
    check_out_time    timestamptz,
    check_out_type    check_out_type,
    -- the scanning device must belong to the instructor who checked in
    CONSTRAINT fk_session_device_owner FOREIGN KEY (device_id, instructor_id)
        REFERENCES devices (device_id, instructor_id) ON DELETE RESTRICT,
    CONSTRAINT ck_session_expected  CHECK (expected_end_time > check_in_time),
    CONSTRAINT ck_session_checkout  CHECK ((check_out_time IS NULL) = (check_out_type IS NULL)),
    CONSTRAINT ck_session_order     CHECK (check_out_time IS NULL OR check_out_time >= check_in_time)
);
-- At most ONE active session per room (UC-3 alt 3a; closes the check-in race)
CREATE UNIQUE INDEX ux_session_active_room       ON occupancy_sessions (room_id)       WHERE check_out_time IS NULL;
-- An instructor can be checked in to at most one room at a time
CREATE UNIQUE INDEX ux_session_active_instructor ON occupancy_sessions (instructor_id) WHERE check_out_time IS NULL;
-- Auto-checkout scan (UC-5) touches only active, expiring sessions
CREATE INDEX ix_session_expiring ON occupancy_sessions (expected_end_time) WHERE check_out_time IS NULL;
-- History / reports (FR-9)
CREATE INDEX ix_session_room_time ON occupancy_sessions (room_id, check_in_time);
CREATE INDEX ix_session_instructor ON occupancy_sessions (instructor_id, check_in_time);
CREATE INDEX ix_session_device ON occupancy_sessions (device_id);

-- ---------------------------------------------------------------------
-- Reporting  (UsageReport ◆— UsageReportEntry)
-- ---------------------------------------------------------------------
CREATE TABLE usage_reports (
    report_id    uuid        PRIMARY KEY DEFAULT uuidv7(),
    period_start date        NOT NULL,
    period_end   date        NOT NULL,
    generated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT ck_report_period CHECK (period_end >= period_start)
);

CREATE TABLE usage_report_entries (
    report_id         uuid    NOT NULL REFERENCES usage_reports (report_id) ON DELETE CASCADE,
    room_id           uuid    NOT NULL REFERENCES rooms (room_id)           ON DELETE RESTRICT,
    entry_date        date    NOT NULL,
    scheduled_minutes integer NOT NULL CHECK (scheduled_minutes >= 0),
    actual_minutes    integer NOT NULL CHECK (actual_minutes >= 0),
    PRIMARY KEY (report_id, room_id, entry_date)          -- entry has no identity of its own
);
CREATE INDEX ix_report_entries_room ON usage_report_entries (room_id);

-- =====================================================================
-- Behaviour kept inside the database
-- =====================================================================

-- Room.status is a denormalised projection of the active session.
-- It is maintained ONLY here, in the same transaction as the session change,
-- and published for real-time clients via LISTEN/NOTIFY (FR-2, NFR-1).
CREATE FUNCTION fn_sync_room_status() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' AND NEW.check_out_time IS NULL THEN
        UPDATE rooms SET status = 'OCCUPIED',  version = version + 1 WHERE room_id = NEW.room_id;
        PERFORM pg_notify('room_status_changed', NEW.room_id::text);
    ELSIF TG_OP = 'UPDATE' AND OLD.check_out_time IS NULL AND NEW.check_out_time IS NOT NULL THEN
        UPDATE rooms SET status = 'AVAILABLE', version = version + 1 WHERE room_id = NEW.room_id;
        PERFORM pg_notify('room_status_changed', NEW.room_id::text);
    END IF;
    RETURN NULL;
END $$;

CREATE TRIGGER trg_sessions_sync_room_status
AFTER INSERT OR UPDATE OF check_out_time ON occupancy_sessions
FOR EACH ROW EXECUTE FUNCTION fn_sync_room_status();

-- UC-5: idempotent auto-checkout. The usage interval is closed at
-- expected_end_time (not at "now"), so FR-9 stays accurate if the job runs late.
CREATE FUNCTION fn_auto_checkout(p_now timestamptz DEFAULT now()) RETURNS integer
LANGUAGE plpgsql AS $$
DECLARE n integer;
BEGIN
    UPDATE occupancy_sessions
       SET check_out_time = expected_end_time,
           check_out_type = 'AUTO'
     WHERE check_out_time IS NULL
       AND expected_end_time <= p_now;
    GET DIAGNOSTICS n = ROW_COUNT;
    RETURN n;
END $$;

-- =====================================================================
-- Views
-- =====================================================================

-- UC-2: rooms with their current status, who occupies them and until when
CREATE VIEW v_room_status AS
SELECT r.room_id, r.code, r.building, r.floor, r.capacity, r.room_type, r.status,
       s.instructor_id AS occupied_by, s.expected_end_time AS occupied_until,
       u.full_name     AS occupied_by_name,
       i.title         AS occupied_by_title,
       s.check_in_time AS occupied_since
FROM rooms r
LEFT JOIN occupancy_sessions s ON s.room_id = r.room_id AND s.check_out_time IS NULL
LEFT JOIN users u              ON u.user_id = s.instructor_id
LEFT JOIN instructors i        ON i.user_id = s.instructor_id;

-- UC-10 / FR-9: scheduled vs. actual minutes per room per day, computed on demand
CREATE VIEW v_usage_scheduled_vs_actual AS
WITH scheduled AS (
    SELECT s.room_id, d::date AS usage_date,
           SUM(EXTRACT(EPOCH FROM (s.end_time - s.start_time)) / 60)::integer AS scheduled_minutes
    FROM schedule_slots s
    CROSS JOIN LATERAL generate_series(s.effective_from, s.effective_to, interval '1 day') AS d
    WHERE EXTRACT(ISODOW FROM d) = s.day_of_week
    GROUP BY s.room_id, d::date
), actual AS (
    SELECT room_id,
           (check_in_time AT TIME ZONE 'Africa/Cairo')::date AS usage_date,   -- campus time zone
           SUM(EXTRACT(EPOCH FROM (check_out_time - check_in_time)) / 60)::integer AS actual_minutes
    FROM occupancy_sessions
    WHERE check_out_time IS NOT NULL
    GROUP BY room_id, (check_in_time AT TIME ZONE 'Africa/Cairo')::date
)
SELECT COALESCE(a.room_id, s.room_id)         AS room_id,
       COALESCE(a.usage_date, s.usage_date)   AS usage_date,
       COALESCE(s.scheduled_minutes, 0)       AS scheduled_minutes,
       COALESCE(a.actual_minutes, 0)          AS actual_minutes,
       COALESCE(a.actual_minutes, 0) - COALESCE(s.scheduled_minutes, 0) AS variance_minutes
FROM scheduled s
FULL OUTER JOIN actual a ON a.room_id = s.room_id AND a.usage_date = s.usage_date;

-- =====================================================================
-- Seed data
-- =====================================================================
INSERT INTO permissions (code, description) VALUES
    ('VIEW_ROOMS',     'View room status board'),
    ('CHECK_IN',       'Check in / check out of rooms'),
    ('MANAGE_USERS',   'Create, edit, deactivate users and set permissions'),
    ('MANAGE_DEVICES', 'Approve or revoke enrolled devices'),
    ('MANAGE_ROOMS',   'Create and edit rooms and QR codes'),
    ('VIEW_REPORTS',   'View usage reports');

