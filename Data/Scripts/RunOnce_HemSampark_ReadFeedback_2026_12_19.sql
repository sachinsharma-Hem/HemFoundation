-- =====================================================================
-- HEM Sampark: "read first" record and daily feedback (2026-12-19)
--
-- Additive and safe to run more than once. Nothing is dropped, changed or
-- deleted. Without these tables HEM Sampark keeps working as before; the
-- quiz is simply not locked and the feedback box is not shown.
-- =====================================================================

BEGIN;

-- 1. A user confirmed "I have read it" for a publication (the Learn stage).
--    The quiz of that publication opens only after this row exists.
CREATE TABLE IF NOT EXISTS public.hemsampark_read (
    id              bigserial PRIMARY KEY,
    user_id         varchar(100) NOT NULL,      -- same key as hemsampark_quiz_submissions.user_id
    daily_entry_id  integer      NOT NULL,
    read_at         timestamp    NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata')
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hemsampark_read_entry_user
    ON public.hemsampark_read (daily_entry_id, user_id);

-- 2. Daily feedback after the quiz: how was today, what did I learn,
--    what will I practise. One row per user per publication.
CREATE TABLE IF NOT EXISTS public.hemsampark_feedback (
    id              bigserial PRIMARY KEY,
    user_id         varchar(100) NOT NULL,
    daily_entry_id  integer      NOT NULL,
    rating          smallint     NOT NULL CHECK (rating BETWEEN 1 AND 5),
    learned         varchar(1000),
    will_practise   varchar(1000),
    created_at      timestamp    NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    updated_at      timestamp
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hemsampark_feedback_entry_user
    ON public.hemsampark_feedback (daily_entry_id, user_id);
CREATE INDEX IF NOT EXISTS ix_hemsampark_feedback_created
    ON public.hemsampark_feedback (created_at DESC);

COMMIT;

-- Check: both rows should say OK
SELECT 'hemsampark_read' AS table_name,
       CASE WHEN to_regclass('public.hemsampark_read') IS NOT NULL THEN 'OK' ELSE 'MISSING' END AS status
UNION ALL
SELECT 'hemsampark_feedback',
       CASE WHEN to_regclass('public.hemsampark_feedback') IS NOT NULL THEN 'OK' ELSE 'MISSING' END;
