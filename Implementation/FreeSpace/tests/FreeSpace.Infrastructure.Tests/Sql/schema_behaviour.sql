-- Behaviour script of the Free Space schema. Differs from the design-time schema_test.sql in two expectations:
-- PostgreSQL 18 reports ON DELETE RESTRICT violations as 23001 (restrict_violation); older releases used 23503.
-- The leading psql meta-command (\set ON_ERROR_STOP) was removed because it is not SQL.
BEGIN;
CREATE TEMP TABLE results(test text, ok boolean);
CREATE FUNCTION pg_temp.expect_fail(name text, stmt text, sqlstate_expected text) RETURNS void LANGUAGE plpgsql AS $$
BEGIN
  BEGIN EXECUTE stmt; INSERT INTO results VALUES (name, false);
  EXCEPTION WHEN OTHERS THEN INSERT INTO results VALUES (name || ' [' || SQLSTATE || ']', SQLSTATE = sqlstate_expected);
  END;
END $$;

-- fixtures
INSERT INTO users(user_id,user_type,username,password_hash,full_name) VALUES
 ('00000000-0000-0000-0000-0000000000a1','INSTRUCTOR','dr.ali','h','Dr Ali'),
 ('00000000-0000-0000-0000-0000000000a2','INSTRUCTOR','ta.sara','h','TA Sara'),
 ('00000000-0000-0000-0000-0000000000b1','ADMIN','admin1','h','Admin');
INSERT INTO instructors(user_id,employee_id,title) VALUES
 ('00000000-0000-0000-0000-0000000000a1','E1','DOCTOR'),
 ('00000000-0000-0000-0000-0000000000a2','E2','TEACHING_ASSISTANT');
INSERT INTO admins(user_id) VALUES ('00000000-0000-0000-0000-0000000000b1');
INSERT INTO rooms(room_id,room_type,code,building,floor,capacity) VALUES
 ('00000000-0000-0000-0000-0000000000c1','LECTURE_HALL','H101','Main',1,200),
 ('00000000-0000-0000-0000-0000000000c2','LAB','L201','Main',2,40);
INSERT INTO lecture_halls(room_id) VALUES ('00000000-0000-0000-0000-0000000000c1');
INSERT INTO labs(room_id,lab_type) VALUES ('00000000-0000-0000-0000-0000000000c2','Computer');
INSERT INTO devices(device_id,instructor_id,public_key,key_algorithm,key_fingerprint,status,approved_at) VALUES
 ('00000000-0000-0000-0000-0000000000d1','00000000-0000-0000-0000-0000000000a1','pkA','ECDSA_P256',repeat('a',64),'APPROVED',now()),
 ('00000000-0000-0000-0000-0000000000d2','00000000-0000-0000-0000-0000000000a2','pkB','ECDSA_P256',repeat('b',64),'APPROVED',now());

-- 1 check-in sets room OCCUPIED via trigger
INSERT INTO occupancy_sessions(room_id,instructor_id,device_id,expected_end_time)
 VALUES ('00000000-0000-0000-0000-0000000000c1','00000000-0000-0000-0000-0000000000a1','00000000-0000-0000-0000-0000000000d1', now()+interval '1 hour');
INSERT INTO results SELECT 'check-in => room OCCUPIED', status='OCCUPIED' AND version=1 FROM rooms WHERE code='H101';

-- 2 second check-in to occupied room rejected (UC-3 alt 3a) -> unique_violation
SELECT pg_temp.expect_fail('occupied room cannot be claimed twice',
 $q$INSERT INTO occupancy_sessions(room_id,instructor_id,device_id,expected_end_time) VALUES ('00000000-0000-0000-0000-0000000000c1','00000000-0000-0000-0000-0000000000a2','00000000-0000-0000-0000-0000000000d2', now()+interval '1 hour')$q$,'23505');
-- 3 same instructor, second room rejected
SELECT pg_temp.expect_fail('instructor cannot be in two rooms',
 $q$INSERT INTO occupancy_sessions(room_id,instructor_id,device_id,expected_end_time) VALUES ('00000000-0000-0000-0000-0000000000c2','00000000-0000-0000-0000-0000000000a1','00000000-0000-0000-0000-0000000000d1', now()+interval '1 hour')$q$,'23505');
-- 4 device of another instructor rejected (composite FK) -> foreign_key_violation
SELECT pg_temp.expect_fail('device must belong to checking-in instructor',
 $q$INSERT INTO occupancy_sessions(room_id,instructor_id,device_id,expected_end_time) VALUES ('00000000-0000-0000-0000-0000000000c2','00000000-0000-0000-0000-0000000000a2','00000000-0000-0000-0000-0000000000d1', now()+interval '1 hour')$q$,'23503');
-- 5 manual checkout frees room
UPDATE occupancy_sessions SET check_out_time=now(), check_out_type='MANUAL' WHERE check_out_time IS NULL;
INSERT INTO results SELECT 'manual check-out => room AVAILABLE', status='AVAILABLE' AND version=2 FROM rooms WHERE code='H101';
-- 6 checkout fields must be set together
SELECT pg_temp.expect_fail('check_out_time without type rejected',
 $q$UPDATE occupancy_sessions SET check_out_type=NULL$q$,'23514');

-- 7 auto-checkout: expired session closed at expected_end, idempotent, ignores non-expired
INSERT INTO occupancy_sessions(room_id,instructor_id,device_id,check_in_time,expected_end_time)
 VALUES ('00000000-0000-0000-0000-0000000000c1','00000000-0000-0000-0000-0000000000a1','00000000-0000-0000-0000-0000000000d1', now()-interval '2 hour', now()-interval '30 minutes');
INSERT INTO occupancy_sessions(room_id,instructor_id,device_id,expected_end_time)
 VALUES ('00000000-0000-0000-0000-0000000000c2','00000000-0000-0000-0000-0000000000a2','00000000-0000-0000-0000-0000000000d2', now()+interval '1 hour');
INSERT INTO results SELECT 'auto-checkout closes only expired (1 row)', fn_auto_checkout()=1;
INSERT INTO results SELECT 'auto-checkout idempotent (0 rows)', fn_auto_checkout()=0;
INSERT INTO results SELECT 'auto-checkout: type AUTO, closed at expected_end, room freed',
  (SELECT count(*)=1 FROM occupancy_sessions s JOIN rooms r USING(room_id) WHERE s.check_out_type='AUTO' AND s.check_out_time=s.expected_end_time AND r.code='H101' AND r.status='AVAILABLE')
  AND (SELECT status='OCCUPIED' FROM rooms WHERE code='L201');

-- 8 discriminator integrity: admin cannot also be instructor
SELECT pg_temp.expect_fail('ADMIN user cannot get an instructors row',
 $q$INSERT INTO instructors(user_id,employee_id,title) VALUES ('00000000-0000-0000-0000-0000000000b1','E9','DOCTOR')$q$,'23503');
SELECT pg_temp.expect_fail('LAB room cannot get a lecture_halls row',
 $q$INSERT INTO lecture_halls(room_id) VALUES ('00000000-0000-0000-0000-0000000000c2')$q$,'23503');
-- 9 username uniqueness case-insensitive (UC-7 alt 2a)
SELECT pg_temp.expect_fail('username unique, case-insensitive',
 $q$INSERT INTO users(user_type,username,password_hash,full_name) VALUES ('ADMIN','DR.ALI','h','dup')$q$,'23505');
-- 10 device checks
SELECT pg_temp.expect_fail('same public key cannot be enrolled twice',
 $q$INSERT INTO devices(instructor_id,public_key,key_algorithm,key_fingerprint) VALUES ('00000000-0000-0000-0000-0000000000a2','pkA','ECDSA_P256',repeat('a',64))$q$,'23505');
SELECT pg_temp.expect_fail('APPROVED device requires approved_at',
 $q$INSERT INTO devices(instructor_id,public_key,key_algorithm,key_fingerprint,status) VALUES ('00000000-0000-0000-0000-0000000000a2','pkC','ECDSA_P256',repeat('c',64),'APPROVED')$q$,'23514');
-- 11 challenge checks
SELECT pg_temp.expect_fail('nonce shorter than 128 bit rejected',
 $q$INSERT INTO scan_challenges(device_id,nonce,expires_at) VALUES ('00000000-0000-0000-0000-0000000000d1','\x0102',now()+interval '1 minute')$q$,'23514');
INSERT INTO scan_challenges(challenge_id,device_id,nonce,expires_at) VALUES ('00000000-0000-0000-0000-0000000000e1','00000000-0000-0000-0000-0000000000d1',decode(md5(random()::text),'hex'),now()+interval '1 minute');
-- atomic single-use consume: first succeeds, second finds nothing
CREATE TEMP TABLE c1 AS WITH u AS (UPDATE scan_challenges SET consumed=true WHERE challenge_id='00000000-0000-0000-0000-0000000000e1' AND device_id='00000000-0000-0000-0000-0000000000d1' AND NOT consumed AND expires_at>=now() RETURNING 1) SELECT count(*) n FROM u;
CREATE TEMP TABLE c2 AS WITH u AS (UPDATE scan_challenges SET consumed=true WHERE challenge_id='00000000-0000-0000-0000-0000000000e1' AND device_id='00000000-0000-0000-0000-0000000000d1' AND NOT consumed AND expires_at>=now() RETURNING 1) SELECT count(*) n FROM u;
INSERT INTO results SELECT 'challenge consumed once, replay finds 0 rows', (SELECT n FROM c1)=1 AND (SELECT n FROM c2)=0;

-- 12 composition cascades
INSERT INTO qr_codes(room_id,token,payload) VALUES ('00000000-0000-0000-0000-0000000000c2','tok1','https://x/scan?t=tok1');
SELECT pg_temp.expect_fail('one QR code per room (1:1)',
 $q$INSERT INTO qr_codes(room_id,token,payload) VALUES ('00000000-0000-0000-0000-0000000000c2','tok2','p')$q$,'23505');
-- 13 history protects against hard delete (RESTRICT)
SELECT pg_temp.expect_fail('cannot hard-delete room with session history',
 $q$DELETE FROM rooms WHERE code='H101'$q$,'23001');
SELECT pg_temp.expect_fail('cannot hard-delete instructor with session history',
 $q$DELETE FROM users WHERE username='dr.ali'$q$,'23001');
-- composition cascade where no history exists
INSERT INTO users(user_id,user_type,username,password_hash,full_name) VALUES ('00000000-0000-0000-0000-0000000000a3','INSTRUCTOR','tmp','h','Tmp');
INSERT INTO instructors(user_id,employee_id,title) VALUES ('00000000-0000-0000-0000-0000000000a3','E3','DOCTOR');
INSERT INTO devices(instructor_id,public_key,key_algorithm,key_fingerprint) VALUES ('00000000-0000-0000-0000-0000000000a3','pkT','ECDSA_P256',repeat('d',64));
DELETE FROM users WHERE username='tmp';
INSERT INTO results SELECT 'deleting user cascades instructor row and devices', NOT EXISTS (SELECT 1 FROM instructors WHERE employee_id='E3') AND NOT EXISTS (SELECT 1 FROM devices WHERE key_fingerprint=repeat('d',64));

-- 14 schedule slots + report view
SELECT pg_temp.expect_fail('slot end must be after start',
 $q$INSERT INTO schedule_slots(room_id,day_of_week,start_time,end_time,effective_from,effective_to) VALUES ('00000000-0000-0000-0000-0000000000c1',1,'10:00','09:00','2026-10-01','2026-12-31')$q$,'23514');
-- fixed-date check: Mondays in Oct 2026, slot 10:00-11:30 (90 min); session Mon 2026-10-05 10:05-10:55 Cairo (50 min)
INSERT INTO schedule_slots(room_id,day_of_week,start_time,end_time,effective_from,effective_to)
 VALUES ('00000000-0000-0000-0000-0000000000c1',1,'10:00','11:30','2026-10-01','2026-10-31');
INSERT INTO occupancy_sessions(room_id,instructor_id,device_id,check_in_time,expected_end_time,check_out_time,check_out_type)
 VALUES ('00000000-0000-0000-0000-0000000000c1','00000000-0000-0000-0000-0000000000a1','00000000-0000-0000-0000-0000000000d1',
         '2026-10-05 10:05+03','2026-10-05 11:05+03','2026-10-05 10:55+03','MANUAL');
INSERT INTO results SELECT 'report view: Oct 5 => scheduled 90, actual 50, variance -40',
  EXISTS (SELECT 1 FROM v_usage_scheduled_vs_actual v JOIN rooms r USING(room_id) WHERE r.code='H101' AND v.usage_date='2026-10-05' AND v.scheduled_minutes=90 AND v.actual_minutes=50 AND v.variance_minutes=-40);
INSERT INTO results SELECT 'report view: unused scheduled Monday Oct 12 => actual 0',
  EXISTS (SELECT 1 FROM v_usage_scheduled_vs_actual v JOIN rooms r USING(room_id) WHERE r.code='H101' AND v.usage_date='2026-10-12' AND v.scheduled_minutes=90 AND v.actual_minutes=0);
INSERT INTO occupancy_sessions(room_id,instructor_id,device_id,check_in_time,expected_end_time,check_out_time,check_out_type)
 VALUES ('00000000-0000-0000-0000-0000000000c1','00000000-0000-0000-0000-0000000000a1','00000000-0000-0000-0000-0000000000d1',
         '2026-10-06 14:00+03','2026-10-06 15:00+03','2026-10-06 14:40+03','MANUAL');
INSERT INTO results SELECT 'report view: unscheduled Tuesday use => scheduled 0, actual 40',
  EXISTS (SELECT 1 FROM v_usage_scheduled_vs_actual v JOIN rooms r USING(room_id) WHERE r.code='H101' AND v.usage_date='2026-10-06' AND v.scheduled_minutes=0 AND v.actual_minutes=40 AND v.variance_minutes=40);
INSERT INTO results SELECT 'room status view shows occupant for L201', EXISTS(SELECT 1 FROM v_room_status WHERE code='L201' AND status='OCCUPIED' AND occupied_by IS NOT NULL);

-- 15 report composition cascade
INSERT INTO usage_reports(report_id,period_start,period_end) VALUES ('00000000-0000-0000-0000-0000000000f1','2026-10-01','2026-10-31');
INSERT INTO usage_report_entries VALUES ('00000000-0000-0000-0000-0000000000f1','00000000-0000-0000-0000-0000000000c1','2026-10-05',90,60);
DELETE FROM usage_reports;
INSERT INTO results SELECT 'deleting report cascades entries', NOT EXISTS (SELECT 1 FROM usage_report_entries);

SELECT CASE WHEN ok THEN 'PASS' ELSE 'FAIL' END AS res, test FROM results ORDER BY ok, test;
SELECT count(*) FILTER (WHERE ok) AS passed, count(*) FILTER (WHERE NOT ok) AS failed FROM results;
ROLLBACK;
