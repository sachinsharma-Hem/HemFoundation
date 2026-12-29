-- Database Manager (admin): history of every change made from the SQL console.
-- Run once. Safe to run again. Nothing existing is changed or deleted.
-- Without this table the console still works; changes are only in the app log.

BEGIN;

CREATE TABLE IF NOT EXISTS public.hf_dbmanager_audit (
    id             bigserial PRIMARY KEY,
    executed_at    timestamp    NOT NULL DEFAULT now(),
    admin_id       bigint,
    admin_name     varchar(200),
    command        varchar(60),
    sql_text       text         NOT NULL,
    affected_rows  integer      NOT NULL DEFAULT 0,
    success        boolean      NOT NULL DEFAULT true,
    error          text,
    duration_ms    integer,
    ip_address     varchar(64)
);

CREATE INDEX IF NOT EXISTS ix_hf_dbmanager_audit_executed_at
    ON public.hf_dbmanager_audit (executed_at DESC);

SELECT 'hf_dbmanager_audit' AS check_item,
       CASE WHEN to_regclass('public.hf_dbmanager_audit') IS NOT NULL THEN 'OK' ELSE 'MISSING' END AS status;

COMMIT;
