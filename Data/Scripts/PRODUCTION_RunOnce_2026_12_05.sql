-- =============================================================================
-- HEMAFOUNDATION - PRODUCTION DATABASE SCRIPT (5 Dec 2026)   PostgreSQL
-- =============================================================================
-- ONE file with EVERY database change from 14 Nov 2026 till 5 Dec 2026.
--
--   PART 1  Everything up to 3 Dec  (= PRODUCTION_RunOnce_2026_12_03.sql)
--   PART 2  Site Settings table + menu             (RunOnce_Update_2026_12_04.sql)
--   PART 3  Inventory Management tables + menus    (RunOnce_Inventory_2026_12_05.sql)
--   PART 4  Teacher MCQ tables                     (RunOnce_TeacherMcq_2026_12_04.sql)
--   PART 5  Notifications tables + menu            (RunOnce_Notifications_2026_12_04.sql)
--   PART 6  Menu order clean-up                    (RunOnce_MenuOrder_2026_12_04.sql)
--
-- HOW TO RUN
--   1. Take a database backup first.
--   2. pgAdmin -> production database -> Query Tool -> open this file -> F5 (Execute).
--   3. Then copy the new build / static files.
--
-- ALREADY RAN THE 3 DEC FILE?  No problem. Every part checks first and skips
--   what already exists, so the whole file is safe to run again. (Part 1
--   step 2 recalculates the affiliate incentive history again; it can take a
--   few minutes and changes nothing that is already right.)
--
-- WHAT IT DOES                                   WHAT IT NEVER DOES
--   - adds missing tables / columns / indexes      - no DROP, no TRUNCATE
--   - adds missing menus and their role rights     - no row is deleted
--   - PART 6 only: renumbers "Menus"."DisplayOrder"
--     so each group has 1, 2, 3 ... (same order as today). The old numbers
--     are copied first to "Menus_OrderBackup_20261204" (undo query at the end).
--
-- Each part shows its own check rows at its end: they should say OK.
-- =============================================================================



-- #############################################################################
-- PART 1 - Everything up to 3 Dec 2026
--   (from Data/Scripts/PRODUCTION_RunOnce_2026_12_03.sql)
-- #############################################################################

-- =============================================================================
-- HEMFOUNDATION - PRODUCTION DATABASE SCRIPT (3 Dec 2026)   PostgreSQL
-- =============================================================================
-- ONE file with EVERY database change made from 14 Nov 2026 till today.
-- It replaces all the earlier files in Data/Scripts:
--     HemSampark_Upgrade.sql, AffiliateIncentive_Indexes.sql,
--     AffiliateIncentive_RangeFunction.sql, RunOnce_AllDatabaseChanges.sql,
--     RunOnce_Update_2026_11_20 / _23 / _24 / _25 / _27.sql
--
-- HOW TO RUN
--   pgAdmin -> production database -> Query Tool -> open this file -> F5 (Execute).
--   Run it BEFORE copying the new build. Take a database backup first.
--
-- SAFE TO RUN AGAIN
--   Every step checks first. Whatever already exists (because one of the older
--   files was run earlier) is simply skipped. It does not matter which of the
--   older files were run before.
--
-- WHAT IT DOES                                   WHAT IT NEVER DOES
--   - adds missing tables / columns / indexes      - no DROP, no TRUNCATE
--   - adds 1 new function (affiliate history)      - no row is deleted
--   - adds missing menus and their role rights     - existing functions
--   - fills affiliate month-wise history once        calculate_ / refresh_ /
--                                                    get_incentive_dashboard_fast
--                                                    are NOT changed
--
--   STEP 1 (one transaction)  - all structure changes. If anything fails,
--                               nothing of step 1 is saved.
--   STEP 2                    - fills affiliate incentive history (can take a
--                               few minutes on a big database).
--   STEP 3                    - CHECK list: every line should say OK.
--
-- HEM STORE: the store has its OWN database (HemStore), made automatically
--   when the store app starts. Nothing for the store is added to this
--   database: the HEM Virtues side only READS existing data (users, the
--   student's total points from hf_sp_getstudentmaincourses). See PART 11.
-- =============================================================================


-- #############################################################################
-- STEP 1 - STRUCTURE (one transaction)
-- #############################################################################
BEGIN;

-- =============================================================================
-- PART 1 - HEM SAMPARK: publication workflow, quiz, PDF        (14-16 Nov)
-- =============================================================================
ALTER TABLE dailysamparkentries
    ADD COLUMN IF NOT EXISTS title             varchar(250),
    ADD COLUMN IF NOT EXISTS status            varchar(20) NOT NULL DEFAULT 'Draft',
    ADD COLUMN IF NOT EXISTS publishedpdfurl   text,
    ADD COLUMN IF NOT EXISTS pdfgeneratedat    timestamp without time zone,
    ADD COLUMN IF NOT EXISTS publishedat       timestamp without time zone,
    ADD COLUMN IF NOT EXISTS contentupdatedat  timestamp without time zone,
    ADD COLUMN IF NOT EXISTS publishedsnapshot text,
    ADD COLUMN IF NOT EXISTS morningmantraen   text,
    ADD COLUMN IF NOT EXISTS morningmantrahi   text,
    ADD COLUMN IF NOT EXISTS valuesinfocusen   text,
    ADD COLUMN IF NOT EXISTS valuesinfocushi   text;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'ck_dailysamparkentries_status'
    ) THEN
        ALTER TABLE dailysamparkentries
            ADD CONSTRAINT ck_dailysamparkentries_status
            CHECK (status IN ('Draft', 'Generated', 'Published', 'Archived'));
    END IF;
END $$;

-- -----------------------------------------------------------------------------
-- 2. dailyquestions: explanation, ordering, enable/disable
-- -----------------------------------------------------------------------------
ALTER TABLE dailyquestions
    ADD COLUMN IF NOT EXISTS explanation  text,
    ADD COLUMN IF NOT EXISTS displayorder integer NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS isactive     boolean NOT NULL DEFAULT true;

-- Keep the current question order (by id) for existing questions.
UPDATE dailyquestions q
SET    displayorder = o.rn
FROM  (SELECT id,
              row_number() OVER (PARTITION BY dailyentryid ORDER BY id) AS rn
       FROM   dailyquestions) o
WHERE  q.id = o.id
  AND  q.displayorder = 0;

-- -----------------------------------------------------------------------------
-- 3. Existing data: keep what users can see today
--    Before this upgrade every entry was visible to users on its date. Entries
--    that already have a PDF become "Published" with that same PDF; entries
--    without a PDF stay "Draft" (generate + publish them from the admin panel).
--    Rows already migrated (publishedat set) are not touched again.
-- -----------------------------------------------------------------------------
UPDATE dailysamparkentries
SET    status           = 'Published',
       publishedpdfurl  = pdfurl,
       pdfgeneratedat   = COALESCE(pdfgeneratedat, updatedat, createdat),
       publishedat      = COALESCE(updatedat, createdat),
       contentupdatedat = COALESCE(contentupdatedat, createdat)
WHERE  status = 'Draft'
  AND  publishedat IS NULL
  AND  pdfurl IS NOT NULL
  AND  pdfurl <> '';

UPDATE dailysamparkentries
SET    contentupdatedat = COALESCE(updatedat, createdat)
WHERE  contentupdatedat IS NULL;

-- -----------------------------------------------------------------------------
-- 4. Indexes
-- -----------------------------------------------------------------------------
CREATE INDEX IF NOT EXISTS ix_dailysamparkentries_entrydate_status
    ON dailysamparkentries (entrydate, status);

CREATE INDEX IF NOT EXISTS ix_dailyquestions_dailyentryid
    ON dailyquestions (dailyentryid);

CREATE INDEX IF NOT EXISTS ix_hemsampark_quiz_answers_submission_id
    ON hemsampark_quiz_answers (submission_id);

CREATE INDEX IF NOT EXISTS ix_hemsampark_quiz_submissions_user_id
    ON hemsampark_quiz_submissions (user_id);

-- One quiz attempt per user per publication. If old duplicate attempts exist
-- this index cannot be created; the script then continues and tells you.
DO $$
BEGIN
    CREATE UNIQUE INDEX IF NOT EXISTS ux_hemsampark_quiz_submissions_entry_user
        ON hemsampark_quiz_submissions (daily_entry_id, user_id);
    RAISE NOTICE 'HEM Sampark: OK';
EXCEPTION WHEN unique_violation THEN
    RAISE NOTICE 'HEM Sampark: columns/indexes OK, but the one-attempt index was SKIPPED because duplicate quiz attempts exist. Find them with: SELECT daily_entry_id, user_id, count(*) FROM hemsampark_quiz_submissions GROUP BY 1,2 HAVING count(*) > 1;';
END $$;

-- =============================================================================
-- PART 2 - HEM SAMPARK: celebration picture, Hindi heading background,
--          footer word "Initiative", section title                (20-25 Nov)
-- =============================================================================
ALTER TABLE dailysamparkentries
    ADD COLUMN IF NOT EXISTS celebrationimageurl text;

ALTER TABLE mastersettings
    ADD COLUMN IF NOT EXISTS hindiheadingbackground boolean NOT NULL DEFAULT false;

-- Footer text: capital "I" in "Initiative" (only the lower-case word is changed).
UPDATE mastersettings
SET    footertext = regexp_replace(footertext, '\minitiative\M', 'Initiative', 'g')
WHERE  footertext ~ '\minitiative\M';

-- Title of the strip above the day's heading in the PDF ("Celebrations Today",
-- "Observance Today" or the admin's own words). Empty = "Celebrations Today".
ALTER TABLE public.dailysamparkentries
    ADD COLUMN IF NOT EXISTS celebrationsectiontitle text;


-- =============================================================================
-- PART 3 - AFFILIATE INCENTIVE: indexes, settings, school activation,
--          one-pass history function                            (14-20 Nov)
-- =============================================================================
CREATE INDEX IF NOT EXISTS ix_projectevaluations_instituteid
    ON "ProjectEvaluations" ("InstituteID");
CREATE INDEX IF NOT EXISTS ix_projectevaluations_studentid
    ON "ProjectEvaluations" ("StudentID");
CREATE INDEX IF NOT EXISTS ix_wj_institutes_referralcode
    ON wj_institutes (referralcode);
CREATE INDEX IF NOT EXISTS ix_wj_studentassociates_instituteid
    ON wj_studentassociates (instituteid);

-- Rates the admin can change from the Admin Incentive Report page.
CREATE TABLE IF NOT EXISTS public.affiliate_incentive_settings
(
    setting_key   text PRIMARY KEY,
    setting_value text NOT NULL,
    updated_at    timestamp without time zone NOT NULL DEFAULT now(),
    updated_by    text
);

INSERT INTO public.affiliate_incentive_settings (setting_key, setting_value, updated_by)
VALUES ('school_rate', '200', 'setup')
ON CONFLICT (setting_key) DO NOTHING;

-- The month each school first became fully active (a school is paid once).
CREATE TABLE IF NOT EXISTS public.affiliate_school_activation
(
    instituteid     integer PRIMARY KEY,
    referralcode    text NOT NULL,
    activated_month date NOT NULL,
    recorded_at     timestamp without time zone NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_affiliate_school_activation_ref_month
    ON public.affiliate_school_activation (referralcode, activated_month);

-- Month-wise count of schools that became fully active in that month.
ALTER TABLE public.incentive_dashboard_cache
    ADD COLUMN IF NOT EXISTS active_schools_in_month integer;

-- One-pass history calculation (latest version; replaces the 16 Nov one).
CREATE OR REPLACE FUNCTION public.refresh_incentive_dashboard_range(
    p_aspnet_user_id text,
    p_from date,
    p_to date,
    p_overwrite_final boolean DEFAULT true)
RETURNS integer
LANGUAGE plpgsql
AS $function$
DECLARE
    v_user_id integer;
    v_join_month date;
    v_referral_code text;
    v_from date;
    v_to date;
    v_rows integer := 0;
BEGIN
    IF p_from IS NULL OR p_to IS NULL THEN
        RETURN 0;
    END IF;

    v_from := date_trunc('month', p_from)::date;
    v_to   := date_trunc('month', p_to)::date;

    IF v_to < v_from OR v_from < date '2000-01-01' THEN
        RETURN 0;
    END IF;

    -- Same lookups as calculate_incentive_dashboard.
    SELECT u.userid, date_trunc('month', u.createddate)::date
    INTO v_user_id, v_join_month
    FROM public.users u
    WHERE u.aspnetuserid = p_aspnet_user_id
    LIMIT 1;

    IF v_user_id IS NULL THEN
        RETURN 0;
    END IF;

    SELECT rc.referralcode
    INTO v_referral_code
    FROM public.wj_referralcodes rc
    WHERE rc.userid = v_user_id
    LIMIT 1;

    -- No referral code: every month is zero (as calculate_incentive_dashboard returns).
    IF v_referral_code IS NULL OR btrim(v_referral_code) = '' THEN

        INSERT INTO public.incentive_dashboard_cache
            (aspnet_user_id, year, month,
             active_students, student_incentive, active_teachers, teacher_incentive,
             active_schools, school_incentive, total_certificates, certificate_incentive,
             green_projects, orange_projects, total_incentive, history, updated_at,
             active_schools_in_month)
        SELECT p_aspnet_user_id,
               extract(year from m)::integer, extract(month from m)::integer,
               0, 0, 0, 0, 0, 0, 0, 0, 200, 300, 0, '[]'::jsonb, now(), 0
        FROM generate_series(v_from, v_to, interval '1 month') AS m
        ON CONFLICT (aspnet_user_id, year, month) DO UPDATE SET
            active_students = 0, student_incentive = 0,
            active_teachers = 0, teacher_incentive = 0,
            active_schools = 0, school_incentive = 0,
            total_certificates = 0, certificate_incentive = 0,
            green_projects = 200, orange_projects = 300,
            total_incentive = 0, history = '[]'::jsonb, updated_at = now(),
            active_schools_in_month = 0
        WHERE p_overwrite_final
           OR incentive_dashboard_cache.active_schools_in_month IS NULL
           OR incentive_dashboard_cache.updated_at <
              (make_date(incentive_dashboard_cache.year, incentive_dashboard_cache.month, 1) + interval '1 month');

        GET DIAGNOSTICS v_rows = ROW_COUNT;
        RETURN v_rows;
    END IF;

    WITH affiliate_institutes AS MATERIALIZED
    (
        SELECT DISTINCT spd.instituteid
        FROM public.vw_school_profile_details spd
        WHERE spd.referralcode = v_referral_code
          AND spd.instituteid IS NOT NULL
    ),

    -- ONE pass over the student log (the original reads it twice per month).
    student_log AS MATERIALIZED
    (
        SELECT sal.instituteid,
               sal.studentid,
               MIN(sal.activity_date) FILTER (WHERE sal.activity_type <> 'Survey') AS first_non_survey,
               MIN(sal.activity_date) AS first_any
        FROM public.hf_view_studentactivitylog sal
        INNER JOIN affiliate_institutes ai ON ai.instituteid = sal.instituteid
        WHERE sal.studentid IS NOT NULL
        GROUP BY sal.instituteid, sal.studentid
    ),

    -- ONE pass over the teacher log (the original reads it twice per month).
    teacher_log AS MATERIALIZED
    (
        SELECT tal.instituteid,
               tal.teacherid,
               MIN(tal.activity_date) AS first_activity_date
        FROM public.hf_view_teacheractivitylog tal
        INNER JOIN affiliate_institutes ai ON ai.instituteid = tal.instituteid
        WHERE tal.teacherid IS NOT NULL
        GROUP BY tal.instituteid, tal.teacherid
    ),

    -- First non-survey activity of each student, counted in the month it happened.
    student_monthly AS
    (
        SELECT date_trunc('month', f.first_activity_date)::date AS month_start,
               COUNT(*)::integer AS active_students
        FROM (
            SELECT sl.studentid, MIN(sl.first_non_survey) AS first_activity_date
            FROM student_log sl
            WHERE sl.first_non_survey IS NOT NULL
            GROUP BY sl.studentid
        ) f
        GROUP BY 1
    ),

    teacher_monthly AS
    (
        SELECT date_trunc('month', f.first_activity_date)::date AS month_start,
               COUNT(*)::integer AS active_teachers
        FROM (
            SELECT tl.teacherid, MIN(tl.first_activity_date) AS first_activity_date
            FROM teacher_log tl
            GROUP BY tl.teacherid
        ) f
        GROUP BY 1
    ),

    certificate_monthly AS
    (
        SELECT date_trunc('month', vc.createdon)::date AS month_start,
               COUNT(*)::integer AS certificate_count
        FROM public.wj_value_certification vc
        INNER JOIN affiliate_institutes ai ON ai.instituteid = vc.instituteid
        WHERE vc.createdon >= v_from - interval '2 months'
          AND vc.createdon <  v_to + interval '1 month'
        GROUP BY 1
    ),

    -- Fully active schools: same rule as the original (current state, not per month).
    student_school_summary AS
    (
        SELECT ai.instituteid,
               COALESCE(spd.associatedstudents, 0)::bigint AS total_students,
               COUNT(DISTINCT sl.studentid)::bigint       AS students_with_activity,
               COALESCE(spd.totalteachers, 0)::bigint     AS total_teachers
        FROM affiliate_institutes ai
        LEFT JOIN public.vw_school_profile_details spd ON spd.instituteid = ai.instituteid
        LEFT JOIN student_log sl ON sl.instituteid = ai.instituteid
        GROUP BY ai.instituteid, spd.associatedstudents, spd.totalteachers
    ),

    active_teacher_school AS
    (
        SELECT tl.instituteid, COUNT(DISTINCT tl.teacherid)::bigint AS active_teachers
        FROM teacher_log tl
        GROUP BY tl.instituteid
    ),

    active_school_count AS
    (
        SELECT COUNT(*)::integer AS active_schools
        FROM student_school_summary sss
        LEFT JOIN active_teacher_school ats ON ats.instituteid = sss.instituteid
        WHERE sss.total_students > 0
          AND sss.students_with_activity = sss.total_students
          AND sss.total_teachers > 0
          AND COALESCE(ats.active_teachers, 0) >= sss.total_teachers
    ),

    -- Schools that are fully active now, with the month the last needed
    -- student or teacher became active (= the month the school became fully
    -- active). A school that was already fully active before the affiliate
    -- joined is counted in the affiliate's first month.
    fully_active_now AS
    (
        SELECT sss.instituteid,
               GREATEST(
                   date_trunc('month', GREATEST(
                       (SELECT MAX(sl.first_any) FROM student_log sl WHERE sl.instituteid = sss.instituteid),
                       (SELECT MAX(tl.first_activity_date) FROM teacher_log tl WHERE tl.instituteid = sss.instituteid)
                   ))::date,
                   COALESCE(v_join_month, date '2000-01-01')
               ) AS computed_month
        FROM student_school_summary sss
        LEFT JOIN active_teacher_school ats ON ats.instituteid = sss.instituteid
        WHERE sss.total_students > 0
          AND sss.students_with_activity = sss.total_students
          AND sss.total_teachers > 0
          AND COALESCE(ats.active_teachers, 0) >= sss.total_teachers
    ),

    -- A school is counted ONCE, in the month it first became fully active.
    -- If that month is already closed and stored, it is counted in the
    -- current month instead, so it is never missed and never counted twice.
    new_activations AS
    (
        INSERT INTO public.affiliate_school_activation (instituteid, referralcode, activated_month, recorded_at)
        SELECT f.instituteid,
               v_referral_code,
               CASE
                   WHEN EXISTS (
                       SELECT 1
                       FROM public.incentive_dashboard_cache c
                       WHERE c.aspnet_user_id = p_aspnet_user_id
                         AND c.year  = extract(year  from f.computed_month)::integer
                         AND c.month = extract(month from f.computed_month)::integer
                         AND c.active_schools_in_month IS NOT NULL
                         AND c.updated_at >= f.computed_month + interval '1 month')
                   THEN date_trunc('month', now())::date
                   ELSE f.computed_month
               END,
               now()
        FROM fully_active_now f
        WHERE f.computed_month IS NOT NULL
        ON CONFLICT (instituteid) DO NOTHING
        RETURNING instituteid, activated_month
    ),

    school_monthly AS
    (
        SELECT x.activated_month AS month_start, COUNT(*)::integer AS schools
        FROM (
            SELECT a.instituteid, a.activated_month
            FROM public.affiliate_school_activation a
            WHERE a.referralcode = v_referral_code
            UNION
            SELECT n.instituteid, n.activated_month FROM new_activations n
        ) x
        GROUP BY 1
    ),

    -- Figures for every month needed, including the two months before the
    -- range (each month's "history" covers itself and the two before it).
    monthly AS
    (
        SELECT m.month_start::date AS month_start,
               COALESCE(sm.active_students, 0)   AS active_students,
               COALESCE(tm.active_teachers, 0)   AS active_teachers,
               COALESCE(cm.certificate_count, 0) AS total_certificates,
               COALESCE(scm.schools, 0)          AS schools_in_month
        FROM generate_series(v_from - interval '2 months', v_to, interval '1 month') AS m(month_start)
        LEFT JOIN student_monthly sm     ON sm.month_start = m.month_start::date
        LEFT JOIN teacher_monthly tm     ON tm.month_start = m.month_start::date
        LEFT JOIN certificate_monthly cm ON cm.month_start = m.month_start::date
        LEFT JOIN school_monthly scm     ON scm.month_start = m.month_start::date
    ),

    result AS
    (
        SELECT mo.month_start,
               mo.active_students,
               mo.active_teachers,
               mo.total_certificates,
               mo.schools_in_month,
               (SELECT active_schools FROM active_school_count) AS active_schools,
               (
                   SELECT jsonb_agg(
                              jsonb_build_object(
                                  'monthName', to_char(h.month_start, 'Mon YYYY'),
                                  'activeStudents', h.active_students,
                                  'activeTeachers', h.active_teachers,
                                  'totalCertificates', h.total_certificates,
                                  'totalIncentive',
                                      (h.active_students * 5 + h.active_teachers * 2 + h.total_certificates * 10))
                              ORDER BY h.month_start)
                   FROM monthly h
                   WHERE h.month_start >= mo.month_start - interval '2 months'
                     AND h.month_start <= mo.month_start
               ) AS history
        FROM monthly mo
        WHERE mo.month_start >= v_from
    )

    INSERT INTO public.incentive_dashboard_cache
        (aspnet_user_id, year, month,
         active_students, student_incentive, active_teachers, teacher_incentive,
         active_schools, school_incentive, total_certificates, certificate_incentive,
         green_projects, orange_projects, total_incentive, history, updated_at,
         active_schools_in_month)
    SELECT p_aspnet_user_id,
           extract(year from r.month_start)::integer,
           extract(month from r.month_start)::integer,
           r.active_students, r.active_students * 5,
           r.active_teachers, r.active_teachers * 2,
           r.active_schools,  r.active_schools * 100,
           r.total_certificates, r.total_certificates * 10,
           200, 300,
           (r.active_students * 5 + r.active_teachers * 2 + r.active_schools * 100 + r.total_certificates * 10),
           COALESCE(r.history, '[]'::jsonb),
           now(),
           r.schools_in_month
    FROM result r
    ON CONFLICT (aspnet_user_id, year, month) DO UPDATE SET
        active_students       = EXCLUDED.active_students,
        student_incentive     = EXCLUDED.student_incentive,
        active_teachers       = EXCLUDED.active_teachers,
        teacher_incentive     = EXCLUDED.teacher_incentive,
        active_schools        = EXCLUDED.active_schools,
        school_incentive      = EXCLUDED.school_incentive,
        total_certificates    = EXCLUDED.total_certificates,
        certificate_incentive = EXCLUDED.certificate_incentive,
        green_projects        = EXCLUDED.green_projects,
        orange_projects       = EXCLUDED.orange_projects,
        total_incentive       = EXCLUDED.total_incentive,
        history               = EXCLUDED.history,
        updated_at            = now(),
        active_schools_in_month = EXCLUDED.active_schools_in_month
    -- A month stored after it ended is final; keep it unless asked to
    -- overwrite (or it has no month-wise school count yet).
    WHERE p_overwrite_final
       OR incentive_dashboard_cache.active_schools_in_month IS NULL
       OR incentive_dashboard_cache.updated_at <
          (make_date(incentive_dashboard_cache.year, incentive_dashboard_cache.month, 1) + interval '1 month');

    GET DIAGNOSTICS v_rows = ROW_COUNT;
    RETURN v_rows;
END;
$function$;


-- =============================================================================
-- PART 4 - PROJECT EVALUATION: indexes for the evaluation summary  (23 Nov)
-- =============================================================================
CREATE INDEX IF NOT EXISTS ix_projectevaluations_type_project
    ON "ProjectEvaluations" ("ProjectType", "ProjectID");
CREATE INDEX IF NOT EXISTS ix_projectevaluations_evaluateddate
    ON "ProjectEvaluations" ("EvaluatedDate");
CREATE INDEX IF NOT EXISTS ix_projectevaluations_evaluatedby
    ON "ProjectEvaluations" ("EvaluatedByUserId");


-- =============================================================================
-- PART 5 - CONGRATULATIONS: contacts, cards, contact details,
--          prasad delivery date                                 (23-26 Nov)
-- =============================================================================
CREATE TABLE IF NOT EXISTS public.congratulation_contacts
(
    id             serial PRIMARY KEY,
    full_name      text     NOT NULL,
    occasion       text     NOT NULL CHECK (occasion IN ('Birthday', 'Anniversary')),
    occasion_day   smallint NOT NULL CHECK (occasion_day BETWEEN 1 AND 31),
    occasion_month smallint NOT NULL CHECK (occasion_month BETWEEN 1 AND 12),
    occasion_year  smallint,
    mobile         text,
    notes          text,
    is_active      boolean  NOT NULL DEFAULT true,
    created_at     timestamp without time zone NOT NULL DEFAULT now(),
    created_by     text,
    updated_at     timestamp without time zone
);

CREATE INDEX IF NOT EXISTS ix_congratulation_contacts_month_day
    ON public.congratulation_contacts (occasion_month, occasion_day)
    WHERE is_active;

CREATE TABLE IF NOT EXISTS public.congratulation_wishes
(
    id           serial PRIMARY KEY,
    contact_id   integer REFERENCES public.congratulation_contacts (id),
    name_on_card text NOT NULL,
    occasion     text NOT NULL CHECK (occasion IN ('Birthday', 'Anniversary')),
    wish_date    date NOT NULL,
    status       text NOT NULL DEFAULT 'Generated' CHECK (status IN ('Generated', 'Delivered')),
    generated_at timestamp without time zone NOT NULL DEFAULT now(),
    generated_by text,
    photo_path   text,
    delivered_at timestamp without time zone,
    delivered_by text
);

-- One card per person, occasion and date.
CREATE UNIQUE INDEX IF NOT EXISTS ux_congratulation_wishes_contact_date
    ON public.congratulation_wishes (contact_id, occasion, wish_date)
    WHERE contact_id IS NOT NULL;

CREATE INDEX IF NOT EXISTS ix_congratulation_wishes_status
    ON public.congratulation_wishes (status, delivered_at DESC);

ALTER TABLE public.congratulation_contacts ADD COLUMN IF NOT EXISTS email   text;
ALTER TABLE public.congratulation_contacts ADD COLUMN IF NOT EXISTS address text;
ALTER TABLE public.congratulation_contacts ADD COLUMN IF NOT EXISTS city    text;
ALTER TABLE public.congratulation_contacts ADD COLUMN IF NOT EXISTS pincode text;

-- Day the prasad was given (after the card). Empty = not given yet.
ALTER TABLE public.congratulation_wishes ADD COLUMN IF NOT EXISTS prasad_delivered_on date;
ALTER TABLE public.congratulation_wishes ADD COLUMN IF NOT EXISTS prasad_saved_by     text;


-- =============================================================================
-- PART 6 - USER MANAGEMENT: role for each admin account          (25 Nov)
-- Empty = the "Admin" role, as before.
-- =============================================================================
ALTER TABLE public."Admins" ADD COLUMN IF NOT EXISTS "RoleName" character varying(256);
CREATE INDEX IF NOT EXISTS ix_admins_email_lower ON public."Admins" (lower("Email"));


-- =============================================================================
-- PART 7 - ACADEMICS: terms, subjects, exam rules, student marks  (25 Nov)
-- If these tables came from the old system they are left exactly as they are.
-- =============================================================================
CREATE TABLE IF NOT EXISTS public.hf_tbl_academicterms
(
    termid        serial PRIMARY KEY,
    instituteid   integer NOT NULL,
    termname      varchar(100),
    academicyear  varchar(20),
    isactive      bit(1) DEFAULT B'1'
);

CREATE TABLE IF NOT EXISTS public.hf_tbl_institutesubjects
(
    subjectid     serial PRIMARY KEY,
    instituteid   integer NOT NULL,
    subjectname   varchar(100),
    subjectcode   varchar(20),
    isactive      bit(1) DEFAULT B'1'
);

CREATE TABLE IF NOT EXISTS public.hf_tbl_examconfigurations
(
    configid      serial PRIMARY KEY,
    instituteid   integer NOT NULL,
    termid        integer NOT NULL,
    standard      varchar(50),
    subjectid     integer NOT NULL,
    maxmarks      numeric(6,2),
    passingmarks  numeric(6,2)
);

CREATE TABLE IF NOT EXISTS public.hf_tbl_studentmarks
(
    markid            serial PRIMARY KEY,
    instituteid       integer NOT NULL,
    studentid         integer NOT NULL,
    configid          integer NOT NULL,
    marksobtained     numeric(6,2),
    isabsent          bit(1) DEFAULT B'0',
    remarks           varchar(200),
    createdby         integer NOT NULL,
    createdtimestamp  timestamp without time zone DEFAULT now(),
    modifiedtimestamp timestamp without time zone DEFAULT now()
);

-- Speed only (plain indexes; safe on existing data).
CREATE INDEX IF NOT EXISTS ix_academicterms_institute     ON public.hf_tbl_academicterms (instituteid);
CREATE INDEX IF NOT EXISTS ix_institutesubjects_institute ON public.hf_tbl_institutesubjects (instituteid);
CREATE INDEX IF NOT EXISTS ix_examconfigurations_lookup   ON public.hf_tbl_examconfigurations (instituteid, termid, subjectid);
CREATE INDEX IF NOT EXISTS ix_studentmarks_config_student ON public.hf_tbl_studentmarks (configid, studentid);
CREATE INDEX IF NOT EXISTS ix_studentmarks_student        ON public.hf_tbl_studentmarks (studentid);


-- =============================================================================
-- PART 8 - PARENT DASHBOARD: children a parent has added          (25 Nov)
-- parentid / childid = users.userid of the parent and of the student.
-- =============================================================================
CREATE TABLE IF NOT EXISTS public.hf_tbl_parentchildassociation
(
    id          serial PRIMARY KEY,
    parentid    integer NOT NULL,
    childid     integer NOT NULL,
    mappeddate  timestamp without time zone DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_parentchild_parent ON public.hf_tbl_parentchildassociation (parentid, childid);
CREATE INDEX IF NOT EXISTS ix_parentchild_child  ON public.hf_tbl_parentchildassociation (childid);


-- =============================================================================
-- PART 9 - LOGIN: one login at a time for each account (India time) (30 Nov)
-- One row per account with the current login. A login on another device asks
-- first, then replaces the row. Rows are only replaced, or removed at logout.
-- =============================================================================
CREATE TABLE IF NOT EXISTS public.user_login_sessions
(
    user_key       text PRIMARY KEY,
    session_token  text NOT NULL,
    device         text,
    ip             text,
    started_at     timestamp without time zone NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    last_seen_at   timestamp without time zone NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata')
);

-- If the table was made by the first version of this script (times in UTC), show the
-- same moments in India time. Rows are kept; only how the time is written changes.
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_schema = 'public' AND table_name = 'user_login_sessions'
                 AND column_name = 'last_seen_at' AND data_type = 'timestamp with time zone') THEN
        ALTER TABLE public.user_login_sessions
            ALTER COLUMN started_at   TYPE timestamp without time zone USING (started_at   AT TIME ZONE 'Asia/Kolkata'),
            ALTER COLUMN last_seen_at TYPE timestamp without time zone USING (last_seen_at AT TIME ZONE 'Asia/Kolkata'),
            ALTER COLUMN started_at   SET DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
            ALTER COLUMN last_seen_at SET DEFAULT (now() AT TIME ZONE 'Asia/Kolkata');
    END IF;
END $$;


-- =============================================================================
-- PART 10 - MENUS AND ROLE RIGHTS
-- A menu is added only when no menu has the same address (with or without
-- "/Index"); a right only when the role exists and does not have it yet.
-- Change them later on the Menus and Role rights pages if needed.
--   Academics                  -> WJ_School   (school)
--   My Report Card             -> WJ_Students (student)
--   My Children                -> HF_PARENT   (parent)
--   Congratulations            -> Admin
--   Hem Sampark Admin          -> Admin
--   Affiliate Incentive Report -> Admin
-- (The super admin sees every menu that any role has.)
-- =============================================================================
INSERT INTO public."Menus" ("ParentId", "MenuName", "Controller", "Action", "RouteUrl", "Icon",
                            "DisplayOrder", "MenuType", "PortalType", "IsVisible", "IsActive", "IsDeleted", "CreatedOn")
SELECT NULL, m.name, m.ctrl, m.act, m.url, m.icon, m.ord, 0, 1, true, true, false, now()
FROM (VALUES
        ('Academics',                  'Academic',        'Index',               '/Academic/Index',               'bi bi-journal-bookmark', 60),
        ('My Report Card',             'Academic',        'Scorecard',           '/Academic/Scorecard',           'bi bi-award',            61),
        ('My Children',                'Parent',          'Index',               '/Parent/Index',                 'bi bi-people',            5),
        ('Congratulations',            'Congratulations', 'Index',               '/Congratulations/Index',        'bi bi-gift',             70),
        ('Hem Sampark Admin',          'HemSampark',      'Admin',               '/HemSampark/Admin',             'bi bi-newspaper',        71),
        ('Affiliate Incentive Report', 'Affiliate',       'AdminIncentiveReport', '/Affiliate/AdminIncentiveReport', 'bi bi-cash-coin',      72)
     ) AS m(name, ctrl, act, url, icon, ord)
WHERE NOT EXISTS (SELECT 1 FROM public."Menus" x
                  WHERE NOT x."IsDeleted"
                    AND regexp_replace(lower(coalesce(x."RouteUrl", '')), '(/index)?/?$', '') =
                        regexp_replace(lower(m.url), '(/index)?/?$', ''));

INSERT INTO public."RoleMenuRights" ("RoleId", "MenuId", "CanView", "CanAdd", "CanEdit", "CanDelete",
                                     "CanExport", "CanPrint", "IsActive", "IsDeleted", "CreatedOn")
SELECT r.id, mn."Id", true, true, true, true, true, true, true, false, now()
FROM (VALUES
        ('WJ_School',   '/Academic/Index'),
        ('WJ_Students', '/Academic/Scorecard'),
        ('HF_PARENT',   '/Parent/Index'),
        ('Admin',       '/Congratulations/Index'),
        ('Admin',       '/HemSampark/Admin'),
        ('Admin',       '/Affiliate/AdminIncentiveReport')
     ) AS w(role_name, url)
JOIN public.aspnetroles r ON r."Name" = w.role_name
JOIN LATERAL (SELECT x."Id" FROM public."Menus" x
              WHERE NOT x."IsDeleted"
                AND regexp_replace(lower(coalesce(x."RouteUrl", '')), '(/index)?/?$', '') =
                    regexp_replace(lower(w.url), '(/index)?/?$', '')
              ORDER BY x."Id" LIMIT 1) mn ON true
WHERE NOT EXISTS (SELECT 1 FROM public."RoleMenuRights" rr WHERE rr."RoleId" = r.id AND rr."MenuId" = mn."Id");


-- =============================================================================
-- PART 11 - HEM STORE LINK
-- Nothing to add in this database. The store keeps its own database
-- (HemStore, created by the store app on its first start). This site only
-- reads existing data for the store: users (login check) and the student's
-- total points (hf_sp_getstudentmaincourses -> globaltotalmarks).
-- Production setting needed instead (appsettings.json / IIS environment):
--   HemStore:StoreUrl     = https://store.hemvirtues.com
--   HemStore:SharedSecret = the same secret as in the store's settings
-- =============================================================================

COMMIT;


-- #############################################################################
-- STEP 2 - AFFILIATE INCENTIVE: fill every affiliate's month-wise history
--          (months already stored after they ended are kept as they are).
--          This is the only part that can take a few minutes.
-- #############################################################################
DO $$
DECLARE
    a        record;
    v_done   integer := 0;
    v_months integer := 0;
    v_failed integer := 0;
BEGIN
    FOR a IN
        SELECT u.aspnetuserid, u.createddate
        FROM   public.users u
        WHERE  u.aspnetuserid IS NOT NULL
          AND  u.userid IN (SELECT DISTINCT v.instituteid FROM public.view_hf_affiliate v)
    LOOP
        BEGIN
            v_months := v_months + public.refresh_incentive_dashboard_range(
                a.aspnetuserid,
                GREATEST(date_trunc('month', a.createddate)::date,
                         (date_trunc('month', now()) - interval '35 months')::date),
                date_trunc('month', now())::date,
                false);
            v_done := v_done + 1;
        EXCEPTION WHEN OTHERS THEN
            v_failed := v_failed + 1;
            RAISE NOTICE 'Affiliate history: affiliate % skipped: %', a.aspnetuserid, SQLERRM;
        END;
    END LOOP;

    RAISE NOTICE 'Affiliate history: % affiliates done, % month rows written, % skipped', v_done, v_months, v_failed;
END $$;

ANALYZE "ProjectEvaluations";
ANALYZE public.incentive_dashboard_cache;
ANALYZE public.affiliate_school_activation;


-- #############################################################################
-- STEP 3 - CHECK: every line should say OK
-- #############################################################################
WITH cols(tbl, col) AS (VALUES
        ('dailysamparkentries', 'status'), ('dailysamparkentries', 'publishedsnapshot'),
        ('dailysamparkentries', 'celebrationimageurl'), ('dailysamparkentries', 'celebrationsectiontitle'),
        ('dailyquestions', 'explanation'), ('mastersettings', 'hindiheadingbackground'),
        ('incentive_dashboard_cache', 'active_schools_in_month'),
        ('congratulation_contacts', 'pincode'), ('congratulation_wishes', 'prasad_delivered_on'),
        ('Admins', 'RoleName')),
     tbls(t) AS (VALUES
        ('affiliate_incentive_settings'), ('affiliate_school_activation'),
        ('congratulation_contacts'), ('congratulation_wishes'),
        ('hf_tbl_academicterms'), ('hf_tbl_institutesubjects'), ('hf_tbl_examconfigurations'), ('hf_tbl_studentmarks'),
        ('hf_tbl_parentchildassociation'), ('user_login_sessions')),
     menus(url, role_name) AS (VALUES
        ('/Academic/Index', 'WJ_School'), ('/Academic/Scorecard', 'WJ_Students'), ('/Parent/Index', 'HF_PARENT'),
        ('/Congratulations/Index', 'Admin'), ('/HemSampark/Admin', 'Admin'), ('/Affiliate/AdminIncentiveReport', 'Admin'))
SELECT 'Table ' || t AS item,
       CASE WHEN to_regclass('public.' || quote_ident(t)) IS NOT NULL THEN 'OK' ELSE 'MISSING' END AS status
FROM tbls
UNION ALL
SELECT 'Column ' || tbl || '.' || col,
       CASE WHEN EXISTS (SELECT 1 FROM information_schema.columns c
                         WHERE c.table_schema = 'public' AND c.table_name = tbl AND c.column_name = col) THEN 'OK' ELSE 'MISSING' END
FROM cols
UNION ALL
SELECT 'Function refresh_incentive_dashboard_range',
       CASE WHEN to_regprocedure('public.refresh_incentive_dashboard_range(text, date, date, boolean)') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL
SELECT 'Login times in India time',
       CASE WHEN EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'user_login_sessions'
                         AND column_name = 'last_seen_at' AND data_type = 'timestamp without time zone') THEN 'OK' ELSE 'NOT IST - run again' END
UNION ALL
SELECT 'Quiz: one attempt per user',
       CASE WHEN to_regclass('public.ux_hemsampark_quiz_submissions_entry_user') IS NOT NULL THEN 'OK'
            ELSE 'SKIPPED (old duplicate attempts; the app still allows only one)' END
UNION ALL
SELECT 'Menu ' || u.url || ' (' || u.role_name || ')',
       CASE WHEN mn.id IS NULL THEN 'MENU MISSING'
            WHEN NOT EXISTS (SELECT 1 FROM public.aspnetroles r WHERE r."Name" = u.role_name) THEN 'OK (role ' || u.role_name || ' not in this database)'
            WHEN EXISTS (SELECT 1 FROM public."RoleMenuRights" rr JOIN public.aspnetroles r ON r.id = rr."RoleId"
                         WHERE r."Name" = u.role_name AND rr."MenuId" = mn.id) THEN 'OK'
            ELSE 'RIGHT MISSING' END
FROM menus u
LEFT JOIN LATERAL (SELECT x."Id" AS id FROM public."Menus" x
                   WHERE NOT x."IsDeleted"
                     AND regexp_replace(lower(coalesce(x."RouteUrl", '')), '(/index)?/?$', '') =
                         regexp_replace(lower(u.url), '(/index)?/?$', '')
                   ORDER BY x."Id" LIMIT 1) mn ON true;


-- #############################################################################
-- PART 2 - Site Settings (4 Dec 2026)
--   (from Data/Scripts/RunOnce_Update_2026_12_04.sql)
-- #############################################################################

-- =============================================================================
-- HEM Virtues - run once (4 Dec 2026)
-- Admin -> Site Settings (home page contact details, footer, 6 app videos,
-- school names).
--
-- Safe to run more than once. Only creates a new table and adds a menu/right
-- when they are missing. Nothing is dropped, truncated or deleted, and no
-- existing row is changed.
--
-- Until this script is run the site keeps showing the current (default) text;
-- only saving on the Site Settings page needs the table.
-- =============================================================================

BEGIN;

-- 1. Settings table (one row per setting; an empty value means "use the default")
CREATE TABLE IF NOT EXISTS public.site_settings (
    setting_key   varchar(100) PRIMARY KEY,
    setting_value text,
    updated_at    timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    updated_by    varchar(100)
);

COMMENT ON TABLE public.site_settings IS
    'Home page / footer / contact settings edited from Admin -> Site Settings. Empty value = default text.';

-- 2. Menu "Site Settings" for the admin panel (added only if no menu has this address)
INSERT INTO public."Menus" ("ParentId", "MenuName", "Controller", "Action", "RouteUrl", "Icon",
                            "DisplayOrder", "MenuType", "PortalType", "IsVisible", "IsActive", "IsDeleted", "CreatedOn")
SELECT NULL, 'Site Settings', 'SiteSettings', 'Index', '/SiteSettings/Index', 'bi bi-sliders', 73, 0, 1, true, true, false, now()
WHERE NOT EXISTS (SELECT 1 FROM public."Menus" x
                  WHERE NOT x."IsDeleted"
                    AND regexp_replace(lower(coalesce(x."RouteUrl", '')), '(/index)?/?$', '') = '/sitesettings');

-- 3. Right for the Admin role (the super admin sees every menu that any role has)
INSERT INTO public."RoleMenuRights" ("RoleId", "MenuId", "CanView", "CanAdd", "CanEdit", "CanDelete",
                                     "CanExport", "CanPrint", "IsActive", "IsDeleted", "CreatedOn")
SELECT r.id, mn."Id", true, true, true, true, true, true, true, false, now()
FROM public.aspnetroles r
JOIN LATERAL (SELECT x."Id" FROM public."Menus" x
              WHERE NOT x."IsDeleted"
                AND regexp_replace(lower(coalesce(x."RouteUrl", '')), '(/index)?/?$', '') = '/sitesettings'
              ORDER BY x."Id" LIMIT 1) mn ON true
WHERE r."Name" = 'Admin'
  AND NOT EXISTS (SELECT 1 FROM public."RoleMenuRights" rr WHERE rr."RoleId" = r.id AND rr."MenuId" = mn."Id");

COMMIT;

-- 4. Check (should show three rows with OK)
SELECT 'site_settings table' AS item,
       CASE WHEN to_regclass('public.site_settings') IS NOT NULL THEN 'OK' ELSE 'MISSING' END AS status
UNION ALL
SELECT 'Site Settings menu',
       CASE WHEN EXISTS (SELECT 1 FROM public."Menus" WHERE NOT "IsDeleted"
                         AND regexp_replace(lower(coalesce("RouteUrl", '')), '(/index)?/?$', '') = '/sitesettings')
            THEN 'OK' ELSE 'MISSING' END
UNION ALL
SELECT 'Site Settings right for Admin',
       CASE WHEN EXISTS (SELECT 1 FROM public."RoleMenuRights" rr
                         JOIN public.aspnetroles r ON r.id = rr."RoleId" AND r."Name" = 'Admin'
                         JOIN public."Menus" m ON m."Id" = rr."MenuId" AND NOT m."IsDeleted"
                         WHERE regexp_replace(lower(coalesce(m."RouteUrl", '')), '(/index)?/?$', '') = '/sitesettings')
            THEN 'OK' ELSE 'MISSING (no Admin role?)' END;


-- #############################################################################
-- PART 3 - Inventory Management (5 Dec 2026)
--   (from Data/Scripts/RunOnce_Inventory_2026_12_05.sql)
-- #############################################################################

-- =============================================================================
-- HEM Virtues - Inventory Management module (run once, 5 Dec 2026)
--
-- Creates the inventory tables (all start with inv_), one default store
-- location, the "Inventory Management" menu with its 14 sub-menus, and full
-- rights on them for the Admin role.
--
-- Safe to run more than once: every table/index uses IF NOT EXISTS, menus and
-- rights are added only when missing. Nothing is dropped, truncated, deleted
-- or changed in any existing table.
-- =============================================================================

BEGIN;

-- -----------------------------------------------------------------------------
-- 1. Masters
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.inv_categories (
    id          serial PRIMARY KEY,
    name        varchar(100) NOT NULL,
    is_active   boolean NOT NULL DEFAULT true,
    created_at  timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by  varchar(150)
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_inv_categories_name ON public.inv_categories (lower(name));

CREATE TABLE IF NOT EXISTS public.inv_locations (
    id          serial PRIMARY KEY,
    name        varchar(150) NOT NULL,
    kind        varchar(30)  NOT NULL DEFAULT 'Location',   -- Store / Department / Branch / Location
    is_default  boolean NOT NULL DEFAULT false,
    is_active   boolean NOT NULL DEFAULT true,
    created_at  timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by  varchar(150)
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_inv_locations_name ON public.inv_locations (lower(name));

CREATE TABLE IF NOT EXISTS public.inv_vendors (
    id          serial PRIMARY KEY,
    name        varchar(200) NOT NULL,
    contact     varchar(150),
    phone       varchar(30),
    email       varchar(150),
    gstin       varchar(30),
    address     varchar(500),
    is_active   boolean NOT NULL DEFAULT true,
    created_at  timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by  varchar(150)
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_inv_vendors_name ON public.inv_vendors (lower(name));

-- -----------------------------------------------------------------------------
-- 2. Items and stock
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.inv_items (
    id            serial PRIMARY KEY,
    item_code     varchar(50)  NOT NULL,
    name          varchar(200) NOT NULL,
    category_id   integer REFERENCES public.inv_categories(id),
    unit          varchar(30)  NOT NULL DEFAULT 'Nos',
    description   varchar(1000),
    image_path    varchar(500),
    is_asset      boolean NOT NULL DEFAULT false,         -- laptop, tablet, mobile, printer ... (tracked one by one)
    opening_stock numeric(14,2) NOT NULL DEFAULT 0,
    min_stock     numeric(14,2) NOT NULL DEFAULT 0,       -- low stock alert quantity
    reorder_qty   numeric(14,2) NOT NULL DEFAULT 0,
    avg_cost      numeric(14,2) NOT NULL DEFAULT 0,       -- weighted average rate, used for stock value
    is_active     boolean NOT NULL DEFAULT true,
    created_at    timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by    varchar(150),
    updated_at    timestamp,
    updated_by    varchar(150),
    CONSTRAINT ck_inv_items_qty CHECK (opening_stock >= 0 AND min_stock >= 0 AND reorder_qty >= 0 AND avg_cost >= 0)
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_inv_items_code ON public.inv_items (lower(item_code));
CREATE INDEX IF NOT EXISTS ix_inv_items_category ON public.inv_items (category_id);

-- Current stock per item and location. Can never go below zero.
CREATE TABLE IF NOT EXISTS public.inv_stock (
    item_id     integer NOT NULL REFERENCES public.inv_items(id),
    location_id integer NOT NULL REFERENCES public.inv_locations(id),
    qty         numeric(14,2) NOT NULL DEFAULT 0,
    updated_at  timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    PRIMARY KEY (item_id, location_id),
    CONSTRAINT ck_inv_stock_not_negative CHECK (qty >= 0)
);

-- Every stock movement (stock ledger). qty is + for stock in, - for stock out.
-- txn_type: OPENING, INWARD, ISSUE, RETURN, DAMAGE, LOST, MISSING, TRANSFER_OUT, TRANSFER_IN, ADJUST_IN, ADJUST_OUT
CREATE TABLE IF NOT EXISTS public.inv_transactions (
    id           bigserial PRIMARY KEY,
    txn_type     varchar(20) NOT NULL,
    item_id      integer NOT NULL REFERENCES public.inv_items(id),
    location_id  integer NOT NULL REFERENCES public.inv_locations(id),
    qty          numeric(14,2) NOT NULL,
    rate         numeric(14,2) NOT NULL DEFAULT 0,
    txn_date     date NOT NULL,
    ref_type     varchar(20),
    ref_id       integer,
    ref_no       varchar(30),
    party        varchar(200),
    remarks      varchar(500),
    created_at   timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by   varchar(150)
);
CREATE INDEX IF NOT EXISTS ix_inv_txn_item_date ON public.inv_transactions (item_id, txn_date, id);
CREATE INDEX IF NOT EXISTS ix_inv_txn_date ON public.inv_transactions (txn_date);

-- -----------------------------------------------------------------------------
-- 3. Purchase and inward
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.inv_purchases (
    id            serial PRIMARY KEY,
    item_id       integer NOT NULL REFERENCES public.inv_items(id),
    vendor_id     integer REFERENCES public.inv_vendors(id),
    qty           numeric(14,2) NOT NULL CHECK (qty > 0),
    unit_price    numeric(14,2) NOT NULL DEFAULT 0 CHECK (unit_price >= 0),
    total_amount  numeric(16,2) NOT NULL DEFAULT 0,
    purchase_date date NOT NULL,
    bill_no       varchar(60),
    bill_path     varchar(500),
    received_qty  numeric(14,2) NOT NULL DEFAULT 0,
    remarks       varchar(500),
    created_at    timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by    varchar(150),
    CONSTRAINT ck_inv_purchases_received CHECK (received_qty >= 0 AND received_qty <= qty)
);
CREATE INDEX IF NOT EXISTS ix_inv_purchases_date ON public.inv_purchases (purchase_date);

CREATE TABLE IF NOT EXISTS public.inv_inwards (
    id           serial PRIMARY KEY,
    purchase_id  integer REFERENCES public.inv_purchases(id),
    item_id      integer NOT NULL REFERENCES public.inv_items(id),
    vendor_id    integer REFERENCES public.inv_vendors(id),
    location_id  integer NOT NULL REFERENCES public.inv_locations(id),
    qty          numeric(14,2) NOT NULL CHECK (qty > 0),
    unit_price   numeric(14,2) NOT NULL DEFAULT 0,
    inward_date  date NOT NULL,
    received_by  varchar(150) NOT NULL,
    challan_no   varchar(60),
    remarks      varchar(500),
    created_at   timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by   varchar(150)
);
CREATE INDEX IF NOT EXISTS ix_inv_inwards_date ON public.inv_inwards (inward_date);

-- -----------------------------------------------------------------------------
-- 4. Issue (outward), return, damage / lost
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.inv_issues (
    id              serial PRIMARY KEY,
    item_id         integer NOT NULL REFERENCES public.inv_items(id),
    location_id     integer NOT NULL REFERENCES public.inv_locations(id),
    asset_id        integer,
    qty             numeric(14,2) NOT NULL CHECK (qty > 0),
    issued_to       varchar(150) NOT NULL,
    issued_to_phone varchar(30),
    department      varchar(150),
    purpose         varchar(300) NOT NULL,
    issue_date      date NOT NULL,
    returnable      boolean NOT NULL DEFAULT true,
    expected_return date,
    returned_qty    numeric(14,2) NOT NULL DEFAULT 0,   -- came back in good condition
    damaged_qty     numeric(14,2) NOT NULL DEFAULT 0,   -- came back damaged
    lost_qty        numeric(14,2) NOT NULL DEFAULT 0,   -- not coming back (lost / missing)
    photo_path      varchar(500),
    remarks         varchar(500),
    created_at      timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by      varchar(150),
    CONSTRAINT ck_inv_issues_settled CHECK (returned_qty >= 0 AND damaged_qty >= 0 AND lost_qty >= 0
                                            AND returned_qty + damaged_qty + lost_qty <= qty)
);
CREATE INDEX IF NOT EXISTS ix_inv_issues_date ON public.inv_issues (issue_date);
CREATE INDEX IF NOT EXISTS ix_inv_issues_person ON public.inv_issues (lower(issued_to));

CREATE TABLE IF NOT EXISTS public.inv_returns (
    id           serial PRIMARY KEY,
    issue_id     integer NOT NULL REFERENCES public.inv_issues(id),
    qty_good     numeric(14,2) NOT NULL DEFAULT 0 CHECK (qty_good >= 0),
    qty_damaged  numeric(14,2) NOT NULL DEFAULT 0 CHECK (qty_damaged >= 0),
    qty_lost     numeric(14,2) NOT NULL DEFAULT 0 CHECK (qty_lost >= 0),
    return_date  date NOT NULL,
    received_by  varchar(150) NOT NULL,
    condition    varchar(300),
    photo_path   varchar(500),
    remarks      varchar(500),
    created_at   timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by   varchar(150),
    CONSTRAINT ck_inv_returns_some CHECK (qty_good + qty_damaged + qty_lost > 0)
);
CREATE INDEX IF NOT EXISTS ix_inv_returns_issue ON public.inv_returns (issue_id);

-- Damaged / missing / lost stock. source = 'Stock' (found in store) or 'Return' (from a person)
CREATE TABLE IF NOT EXISTS public.inv_damages (
    id           serial PRIMARY KEY,
    item_id      integer NOT NULL REFERENCES public.inv_items(id),
    location_id  integer NOT NULL REFERENCES public.inv_locations(id),
    kind         varchar(20) NOT NULL CHECK (kind IN ('Damaged', 'Missing', 'Lost')),
    qty          numeric(14,2) NOT NULL CHECK (qty > 0),
    source       varchar(20) NOT NULL DEFAULT 'Stock',
    issue_id     integer REFERENCES public.inv_issues(id),
    asset_id     integer,
    person       varchar(150),
    report_date  date NOT NULL,
    photo_path   varchar(500),
    remarks      varchar(500),
    created_at   timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by   varchar(150)
);
CREATE INDEX IF NOT EXISTS ix_inv_damages_date ON public.inv_damages (report_date);

-- -----------------------------------------------------------------------------
-- 5. Assets (one row per physical asset)
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.inv_assets (
    id              serial PRIMARY KEY,
    asset_tag       varchar(50) NOT NULL,
    item_id         integer NOT NULL REFERENCES public.inv_items(id),
    serial_no       varchar(100),
    brand           varchar(100),
    model           varchar(100),
    purchase_date   date,
    purchase_price  numeric(14,2),
    warranty_till   date,
    location_id     integer REFERENCES public.inv_locations(id),
    status          varchar(20) NOT NULL DEFAULT 'In Stock',  -- In Stock / Assigned / Damaged / Lost / Retired
    current_holder  varchar(150),
    current_issue_id integer,
    remarks         varchar(500),
    created_at      timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by      varchar(150),
    updated_at      timestamp,
    updated_by      varchar(150)
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_inv_assets_tag ON public.inv_assets (lower(asset_tag));
CREATE UNIQUE INDEX IF NOT EXISTS ux_inv_assets_serial ON public.inv_assets (item_id, lower(serial_no)) WHERE serial_no IS NOT NULL AND serial_no <> '';

CREATE TABLE IF NOT EXISTS public.inv_asset_assignments (
    id             serial PRIMARY KEY,
    asset_id       integer NOT NULL REFERENCES public.inv_assets(id),
    issue_id       integer REFERENCES public.inv_issues(id),
    assigned_to    varchar(150) NOT NULL,
    department     varchar(150),
    assigned_date  date NOT NULL,
    returned_date  date,
    condition_out  varchar(300),
    condition_in   varchar(300),
    photo_out      varchar(500),
    photo_in       varchar(500),
    created_at     timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by     varchar(150)
);
CREATE INDEX IF NOT EXISTS ix_inv_asset_assign_asset ON public.inv_asset_assignments (asset_id);

-- -----------------------------------------------------------------------------
-- 6. Transfer and adjustment
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.inv_transfers (
    id               serial PRIMARY KEY,
    item_id          integer NOT NULL REFERENCES public.inv_items(id),
    from_location_id integer NOT NULL REFERENCES public.inv_locations(id),
    to_location_id   integer NOT NULL REFERENCES public.inv_locations(id),
    qty              numeric(14,2) NOT NULL CHECK (qty > 0),
    transfer_date    date NOT NULL,
    remarks          varchar(500),
    created_at       timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by       varchar(150),
    CONSTRAINT ck_inv_transfers_places CHECK (from_location_id <> to_location_id)
);

CREATE TABLE IF NOT EXISTS public.inv_adjustments (
    id              serial PRIMARY KEY,
    item_id         integer NOT NULL REFERENCES public.inv_items(id),
    location_id     integer NOT NULL REFERENCES public.inv_locations(id),
    system_qty      numeric(14,2) NOT NULL,
    physical_qty    numeric(14,2) NOT NULL CHECK (physical_qty >= 0),
    difference      numeric(14,2) NOT NULL,
    reason          varchar(300) NOT NULL,
    adjust_date     date NOT NULL,
    created_at      timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by      varchar(150)
);

-- -----------------------------------------------------------------------------
-- 7. Starting data: one default store, a few categories
-- -----------------------------------------------------------------------------
INSERT INTO public.inv_locations (name, kind, is_default, created_by)
SELECT 'Main Store', 'Store', true, 'setup'
WHERE NOT EXISTS (SELECT 1 FROM public.inv_locations);

INSERT INTO public.inv_categories (name, created_by)
SELECT c, 'setup'
FROM (VALUES ('Stationery'), ('Electronics'), ('IT Assets'), ('Furniture'), ('Books & Kits'), ('Others')) v(c)
WHERE NOT EXISTS (SELECT 1 FROM public.inv_categories);

-- -----------------------------------------------------------------------------
-- 8. Menu: "Inventory Management" with sub-menus, rights for the Admin role
--    (change who sees what later on the Role rights page)
-- -----------------------------------------------------------------------------
INSERT INTO public."Menus" ("ParentId", "MenuName", "Controller", "Action", "RouteUrl", "Icon",
                            "DisplayOrder", "MenuType", "PortalType", "IsVisible", "IsActive", "IsDeleted", "CreatedOn")
SELECT NULL, 'Inventory Management', 'Inventory', 'Dashboard', '/Inventory', 'bi bi-box-seam', 74, 0, 1, true, true, false, now()
WHERE NOT EXISTS (SELECT 1 FROM public."Menus" WHERE NOT "IsDeleted" AND "ParentId" IS NULL
                  AND lower(coalesce("RouteUrl", '')) = '/inventory');

INSERT INTO public."Menus" ("ParentId", "MenuName", "Controller", "Action", "RouteUrl", "Icon",
                            "DisplayOrder", "MenuType", "PortalType", "IsVisible", "IsActive", "IsDeleted", "CreatedOn")
SELECT p."Id", s.name, 'Inventory', s.act, '/Inventory/' || s.act, s.icon, s.ord, 1, 1, true, true, false, now()
FROM (VALUES
        ('Inventory Dashboard',    'Dashboard',   'bi bi-speedometer2',          1),
        ('Item Master',            'Items',       'bi bi-box',                   2),
        ('Stock Purchase',         'Purchases',   'bi bi-cart-plus',             3),
        ('Stock Inward',           'Inward',      'bi bi-box-arrow-in-down',     4),
        ('Stock Outward / Issue',  'Issue',       'bi bi-box-arrow-up',          5),
        ('Stock Return',           'Returns',     'bi bi-arrow-counterclockwise',6),
        ('Pending Items',          'Pending',     'bi bi-hourglass-split',       7),
        ('Damaged / Lost Items',   'Damage',      'bi bi-exclamation-octagon',   8),
        ('Asset Tracking',         'Assets',      'bi bi-laptop',                9),
        ('Stock Transfer',         'Transfers',   'bi bi-arrow-left-right',     10),
        ('Stock Adjustment',       'Adjustments', 'bi bi-sliders2',             11),
        ('Low Stock Alerts',       'LowStock',    'bi bi-bell',                 12),
        ('Inventory Reports',      'Reports',     'bi bi-file-earmark-bar-graph',13),
        ('Vendors & Locations',    'Masters',     'bi bi-shop',                 14)
     ) AS s(name, act, icon, ord)
JOIN LATERAL (SELECT "Id" FROM public."Menus" WHERE NOT "IsDeleted" AND "ParentId" IS NULL
              AND lower(coalesce("RouteUrl", '')) = '/inventory' ORDER BY "Id" LIMIT 1) p ON true
WHERE NOT EXISTS (SELECT 1 FROM public."Menus" x WHERE NOT x."IsDeleted"
                  AND lower(coalesce(x."RouteUrl", '')) = lower('/Inventory/' || s.act));

INSERT INTO public."RoleMenuRights" ("RoleId", "MenuId", "CanView", "CanAdd", "CanEdit", "CanDelete",
                                     "CanExport", "CanPrint", "IsActive", "IsDeleted", "CreatedOn")
SELECT r.id, m."Id", true, true, true, true, true, true, true, false, now()
FROM public.aspnetroles r
JOIN public."Menus" m ON NOT m."IsDeleted" AND lower(coalesce(m."RouteUrl", '')) LIKE '/inventory%'
WHERE r."Name" = 'Admin'
  AND NOT EXISTS (SELECT 1 FROM public."RoleMenuRights" rr WHERE rr."RoleId" = r.id AND rr."MenuId" = m."Id");

COMMIT;

-- -----------------------------------------------------------------------------
-- 9. Check (every row should say OK)
-- -----------------------------------------------------------------------------
SELECT 'Inventory tables (14)' AS item,
       CASE WHEN count(*) = 14 THEN 'OK' ELSE 'MISSING: ' || (14 - count(*))::text END AS status
FROM information_schema.tables
WHERE table_schema = 'public' AND table_name IN ('inv_categories','inv_locations','inv_vendors','inv_items','inv_stock',
      'inv_transactions','inv_purchases','inv_inwards','inv_issues','inv_returns','inv_damages','inv_assets',
      'inv_asset_assignments','inv_transfers')
UNION ALL
SELECT 'Adjustment table', CASE WHEN to_regclass('public.inv_adjustments') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL
SELECT 'Default store location', CASE WHEN EXISTS (SELECT 1 FROM public.inv_locations WHERE is_default) THEN 'OK' ELSE 'MISSING' END
UNION ALL
SELECT 'Inventory menus (1 + 14)',
       CASE WHEN count(*) >= 15 THEN 'OK' ELSE 'MISSING: found ' || count(*)::text END
FROM public."Menus" WHERE NOT "IsDeleted" AND lower(coalesce("RouteUrl", '')) LIKE '/inventory%'
UNION ALL
SELECT 'Admin rights on inventory menus',
       CASE WHEN count(*) >= 15 THEN 'OK' ELSE 'MISSING (no Admin role?): found ' || count(*)::text END
FROM public."RoleMenuRights" rr
JOIN public.aspnetroles r ON r.id = rr."RoleId" AND r."Name" = 'Admin'
JOIN public."Menus" m ON m."Id" = rr."MenuId" AND NOT m."IsDeleted"
WHERE lower(coalesce(m."RouteUrl", '')) LIKE '/inventory%';


-- #############################################################################
-- PART 4 - Teacher MCQ (4 Dec 2026)
--   (from Data/Scripts/RunOnce_TeacherMcq_2026_12_04.sql)
-- #############################################################################

-- =============================================================================
-- HEM Virtues - run once (4 Dec 2026)
-- Teacher MCQ: a teacher builds an MCQ test from the existing question bank
-- (questions / questionoption) and/or their own new questions, and assigns it
-- to all students of a standard or to selected students. Students take it
-- from their dashboard. Points are kept separately in these tables.
--
-- Safe to run more than once. Only creates NEW tables and indexes when they
-- are missing. Nothing is dropped, truncated or deleted, and no existing
-- table or row is changed. The question bank is only read: a picked bank
-- question is copied into hf_tmcq_question / hf_tmcq_option.
--
-- Until this script is run the Teacher MCQ pages show a "setup needed" note.
-- =============================================================================

BEGIN;

-- 1. One test (assignment) made by a teacher
CREATE TABLE IF NOT EXISTS public.hf_tmcq_assignment (
    id              serial PRIMARY KEY,
    teacher_id      integer      NOT NULL,             -- users.userid of the teacher
    institute_id    integer,                           -- teacher's school
    standard        varchar(20)  NOT NULL,
    division        varchar(20),                       -- NULL = every division
    title           varchar(200) NOT NULL,
    instructions    text,
    target_mode     varchar(10)  NOT NULL DEFAULT 'standard'
                    CHECK (target_mode IN ('standard', 'selected')),
    due_date        timestamp,                         -- IST, NULL = no last date
    show_answers    boolean      NOT NULL DEFAULT true, -- show right answers after submit
    is_active       boolean      NOT NULL DEFAULT true,
    created_date    timestamp    NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    modified_date   timestamp
);
CREATE INDEX IF NOT EXISTS ix_hf_tmcq_assignment_teacher ON public.hf_tmcq_assignment (teacher_id);
CREATE INDEX IF NOT EXISTS ix_hf_tmcq_assignment_class   ON public.hf_tmcq_assignment (institute_id, standard);

-- 2. Questions of a test (bank questions are copied here, custom ones are new)
CREATE TABLE IF NOT EXISTS public.hf_tmcq_question (
    id                 serial PRIMARY KEY,
    assignment_id      integer     NOT NULL REFERENCES public.hf_tmcq_assignment (id),
    source             varchar(10) NOT NULL DEFAULT 'custom' CHECK (source IN ('bank', 'custom')),
    source_question_id integer,                        -- questions.questionid when source = 'bank'
    question_text      text        NOT NULL,
    explanation        text,
    marks              integer     NOT NULL DEFAULT 1,
    display_order      integer     NOT NULL DEFAULT 0,
    created_date       timestamp   NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata')
);
CREATE INDEX IF NOT EXISTS ix_hf_tmcq_question_assignment ON public.hf_tmcq_question (assignment_id);

-- 3. Options of a question (exactly one is correct)
CREATE TABLE IF NOT EXISTS public.hf_tmcq_option (
    id             serial PRIMARY KEY,
    question_id    integer NOT NULL REFERENCES public.hf_tmcq_question (id),
    option_text    text    NOT NULL,
    is_correct     boolean NOT NULL DEFAULT false,
    display_order  integer NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_hf_tmcq_option_question ON public.hf_tmcq_option (question_id);

-- 4. Selected students (only for target_mode = 'selected')
CREATE TABLE IF NOT EXISTS public.hf_tmcq_target (
    id             serial PRIMARY KEY,
    assignment_id  integer NOT NULL REFERENCES public.hf_tmcq_assignment (id),
    student_id     integer NOT NULL,
    CONSTRAINT uq_hf_tmcq_target UNIQUE (assignment_id, student_id)
);
CREATE INDEX IF NOT EXISTS ix_hf_tmcq_target_student ON public.hf_tmcq_target (student_id);

-- 5. A student's submitted attempt (one per student per test) = the points
CREATE TABLE IF NOT EXISTS public.hf_tmcq_attempt (
    id              serial PRIMARY KEY,
    assignment_id   integer   NOT NULL REFERENCES public.hf_tmcq_assignment (id),
    student_id      integer   NOT NULL,
    score           integer   NOT NULL DEFAULT 0,      -- points gained
    total_marks     integer   NOT NULL DEFAULT 0,
    correct_count   integer   NOT NULL DEFAULT 0,
    question_count  integer   NOT NULL DEFAULT 0,
    started_date    timestamp,
    submitted_date  timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    CONSTRAINT uq_hf_tmcq_attempt UNIQUE (assignment_id, student_id)
);
CREATE INDEX IF NOT EXISTS ix_hf_tmcq_attempt_student ON public.hf_tmcq_attempt (student_id);

-- 6. The student's answer to each question
CREATE TABLE IF NOT EXISTS public.hf_tmcq_answer (
    id                  serial PRIMARY KEY,
    attempt_id          integer NOT NULL REFERENCES public.hf_tmcq_attempt (id),
    question_id         integer NOT NULL REFERENCES public.hf_tmcq_question (id),
    selected_option_id  integer,                       -- NULL = skipped
    is_correct          boolean NOT NULL DEFAULT false,
    marks_awarded       integer NOT NULL DEFAULT 0,
    CONSTRAINT uq_hf_tmcq_answer UNIQUE (attempt_id, question_id)
);

COMMIT;


-- #############################################################################
-- PART 5 - Notifications (4 Dec 2026)
--   (from Data/Scripts/RunOnce_Notifications_2026_12_04.sql)
-- #############################################################################

-- =============================================================================
-- HEM Virtues - run once (4 Dec 2026)
-- Notifications: one central place for in-app notifications (bell icon at the
-- top of every page) and the admin page Admin -> Notifications.
--
-- Safe to run more than once. Only creates NEW tables / indexes and adds one
-- menu + right when they are missing. Nothing is dropped, truncated or
-- deleted, and no existing row is changed.
--
-- Until this script is run the bell stays hidden and nothing else changes.
-- =============================================================================

BEGIN;

-- 1. A notification (one row per message, whoever it goes to)
CREATE TABLE IF NOT EXISTS public.hf_notification (
    id               bigserial PRIMARY KEY,
    title            varchar(200)  NOT NULL,
    message          text          NOT NULL,
    link             varchar(500),                   -- where a click goes ("/Student/McqTests?open=5")
    category         varchar(40)   NOT NULL DEFAULT 'manual',
                                                     -- manual, mcq_assigned, mcq_submitted, affiliate_bill,
                                                     -- affiliate_expense, bulk_upload
    target_type      varchar(20)   NOT NULL,         -- role, institute, student, user
    target_summary   varchar(500),                   -- e.g. "Role: WJ_Teacher" / "3 students"
    event_key        varchar(200),                   -- set for automatic ones: stops duplicates on retry
    created_by_kind  varchar(10),                    -- admin / user / system
    created_by_id    bigint,
    created_by_name  varchar(200),
    status           varchar(20)   NOT NULL DEFAULT 'queued',   -- queued -> sent (or failed)
    recipient_count  integer       NOT NULL DEFAULT 0,
    error            text,
    created_date     timestamp     NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    sent_date        timestamp
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hf_notification_event ON public.hf_notification (event_key) WHERE event_key IS NOT NULL;
CREATE INDEX IF NOT EXISTS ix_hf_notification_created ON public.hf_notification (created_date DESC);
CREATE INDEX IF NOT EXISTS ix_hf_notification_queued  ON public.hf_notification (status) WHERE status = 'queued';

-- 2. What the sender chose (several rows when several roles / schools / students / users were picked)
CREATE TABLE IF NOT EXISTS public.hf_notification_target (
    id               bigserial PRIMARY KEY,
    notification_id  bigint       NOT NULL REFERENCES public.hf_notification (id),
    target_type      varchar(20)  NOT NULL,          -- role, institute, student, user, admin
    target_value     varchar(200) NOT NULL,          -- role name / instituteid / studentid / userid / admin id
    audience         varchar(20),                    -- institute only: all, students, teachers, school
    target_label     varchar(300)
);
CREATE INDEX IF NOT EXISTS ix_hf_notification_target_n ON public.hf_notification_target (notification_id);

-- 3. Who receives it, and whether they have read it (history is kept)
--    recipient_kind 'user' = users.userid (students, teachers, schools, affiliates, parents...)
--    recipient_kind 'admin' = "Admins"."Id" (admin panel accounts)
CREATE TABLE IF NOT EXISTS public.hf_notification_recipient (
    id               bigserial PRIMARY KEY,
    notification_id  bigint      NOT NULL REFERENCES public.hf_notification (id),
    recipient_kind   varchar(10) NOT NULL,
    recipient_id     bigint      NOT NULL,
    is_read          boolean     NOT NULL DEFAULT false,
    read_date        timestamp,
    delivered_date   timestamp   NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    CONSTRAINT uq_hf_notification_recipient UNIQUE (notification_id, recipient_kind, recipient_id)
);
CREATE INDEX IF NOT EXISTS ix_hf_notification_recipient_inbox
    ON public.hf_notification_recipient (recipient_kind, recipient_id, notification_id DESC);
CREATE INDEX IF NOT EXISTS ix_hf_notification_recipient_unread
    ON public.hf_notification_recipient (recipient_kind, recipient_id) WHERE NOT is_read;

-- 4. Menu "Notifications" for the admin panel (added only if no menu has this address)
INSERT INTO public."Menus" ("ParentId", "MenuName", "Controller", "Action", "RouteUrl", "Icon",
                            "DisplayOrder", "MenuType", "PortalType", "IsVisible", "IsActive", "IsDeleted", "CreatedOn")
SELECT NULL, 'Notifications', 'Notifications', 'Manage', '/Notifications/Manage', 'bi bi-bell',
       (SELECT coalesce(max("DisplayOrder"), 0) + 1 FROM public."Menus" WHERE "ParentId" IS NULL AND NOT "IsDeleted"),
       0, 1, true, true, false, now()
WHERE NOT EXISTS (SELECT 1 FROM public."Menus" x
                  WHERE NOT x."IsDeleted"
                    AND lower(coalesce(x."RouteUrl", '')) = '/notifications/manage');

-- 5. Right for the Admin role (the super admin sees every menu that any role has)
INSERT INTO public."RoleMenuRights" ("RoleId", "MenuId", "CanView", "CanAdd", "CanEdit", "CanDelete",
                                     "CanExport", "CanPrint", "IsActive", "IsDeleted", "CreatedOn")
SELECT r.id, mn."Id", true, true, true, true, true, true, true, false, now()
FROM public.aspnetroles r
JOIN LATERAL (SELECT x."Id" FROM public."Menus" x
              WHERE NOT x."IsDeleted" AND lower(coalesce(x."RouteUrl", '')) = '/notifications/manage'
              ORDER BY x."Id" LIMIT 1) mn ON true
WHERE r."Name" = 'Admin'
  AND NOT EXISTS (SELECT 1 FROM public."RoleMenuRights" rr WHERE rr."RoleId" = r.id AND rr."MenuId" = mn."Id");

COMMIT;

-- 6. Check (should show OK on every row)
SELECT 'hf_notification tables' AS item,
       CASE WHEN to_regclass('public.hf_notification_recipient') IS NOT NULL THEN 'OK' ELSE 'MISSING' END AS status
UNION ALL
SELECT 'Notifications menu',
       CASE WHEN EXISTS (SELECT 1 FROM public."Menus" WHERE NOT "IsDeleted" AND lower(coalesce("RouteUrl", '')) = '/notifications/manage')
            THEN 'OK' ELSE 'MISSING' END;


-- #############################################################################
-- PART 6 - Menu order clean-up (4 Dec 2026). Keep this LAST: parts 2-5 add menus.
--   (from Data/Scripts/RunOnce_MenuOrder_2026_12_04.sql)
-- #############################################################################

-- =====================================================================
-- Menu order clean-up (run once, manually)
--
-- Many menus share the same "DisplayOrder" inside one group (same parent).
-- From now on the Menu Management page allows each number only once per
-- group and changes order only by swapping (up/down arrows).
--
-- This script gives every group clean numbers 1, 2, 3 … keeping the order
-- the sidebar shows today (old order, then Id). "Dashboard" stays first at
-- the top level. Nothing is dropped or deleted; only "DisplayOrder" (and
-- "UpdatedOn") of rows whose number changes are updated.
--
-- A copy of the old numbers is kept in "Menus_OrderBackup_20261204", so
-- the change can be undone (see the end of this file).
-- =====================================================================

-- 1) Preview: groups that have repeated numbers today
SELECT coalesce(m."ParentId"::text, '(top level)') AS parent_group,
       m."DisplayOrder", count(*) AS menus_with_this_number,
       string_agg(m."MenuName", ', ' ORDER BY m."Id") AS menus
FROM "Menus" m
WHERE m."IsDeleted" = false
GROUP BY m."ParentId", m."DisplayOrder"
HAVING count(*) > 1
ORDER BY 1, 2;

-- 2) Keep a copy of the current numbers (created once; not overwritten)
CREATE TABLE IF NOT EXISTS "Menus_OrderBackup_20261204" AS
SELECT "Id", "ParentId", "MenuName", "DisplayOrder", now() AS "BackedUpOn"
FROM "Menus";

-- 3) Renumber each group 1..n
BEGIN;

WITH ranked AS (
    SELECT "Id",
           row_number() OVER (
               PARTITION BY "ParentId"
               ORDER BY CASE WHEN "ParentId" IS NULL AND lower("MenuName") = 'dashboard' THEN 0 ELSE 1 END,
                        "DisplayOrder", "Id") AS new_order
    FROM "Menus"
    WHERE "IsDeleted" = false
)
UPDATE "Menus" m
SET "DisplayOrder" = r.new_order,
    "UpdatedOn" = now()
FROM ranked r
WHERE m."Id" = r."Id"
  AND m."DisplayOrder" IS DISTINCT FROM r.new_order;

COMMIT;

-- 4) Check: this should return no rows
SELECT "ParentId", "DisplayOrder", count(*)
FROM "Menus"
WHERE "IsDeleted" = false
GROUP BY "ParentId", "DisplayOrder"
HAVING count(*) > 1;

-- 5) Result
SELECT coalesce(p."MenuName", '(top level)') AS parent, m."DisplayOrder", m."MenuName"
FROM "Menus" m
LEFT JOIN "Menus" p ON p."Id" = m."ParentId"
WHERE m."IsDeleted" = false
ORDER BY p."DisplayOrder" NULLS FIRST, p."Id", m."DisplayOrder";

-- ---------------------------------------------------------------------
-- Undo (only if needed): put the old numbers back
-- UPDATE "Menus" m SET "DisplayOrder" = b."DisplayOrder"
-- FROM "Menus_OrderBackup_20261204" b WHERE b."Id" = m."Id";
-- ---------------------------------------------------------------------
