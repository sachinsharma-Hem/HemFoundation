-- Affiliate Attendance -> Attendance Mail Trigger: saved mail schedules.
-- Run once. Safe to run again. Nothing existing is changed or deleted.

BEGIN;

CREATE TABLE IF NOT EXISTS public.hf_attendance_mail_schedule (
    id                      bigserial PRIMARY KEY,
    name                    varchar(150) NOT NULL,
    recipient_affiliate_id  bigint,
    recipient_name          varchar(150),
    emails                  text         NOT NULL,
    affiliate_ids           text         NOT NULL DEFAULT '',   -- comma separated; empty = all affiliates
    frequency               varchar(20)  NOT NULL DEFAULT 'Weekly',
    week_start_day          integer      NOT NULL DEFAULT 1,    -- 0 = Sunday ... 6 = Saturday
    send_hour               integer      NOT NULL DEFAULT 9,    -- IST
    include_performance     boolean      NOT NULL DEFAULT false,
    is_active               boolean      NOT NULL DEFAULT true,
    is_deleted              boolean      NOT NULL DEFAULT false,
    last_period_key         varchar(40),
    last_sent_on            timestamp,
    last_status             varchar(200),
    last_error              text,
    created_by              bigint,
    created_on              timestamp    NOT NULL DEFAULT now(),
    updated_by              bigint,
    updated_on              timestamp
);

SELECT 'hf_attendance_mail_schedule' AS check_item,
       CASE WHEN to_regclass('public.hf_attendance_mail_schedule') IS NOT NULL THEN 'OK' ELSE 'MISSING' END AS status;

COMMIT;
