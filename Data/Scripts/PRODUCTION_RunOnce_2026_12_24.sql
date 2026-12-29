-- =====================================================================
-- HEM Foundation: PRODUCTION run-once SQL, 24 Dec 2026
-- Everything after PRODUCTION_RunOnce_2026_12_05.sql (5 Dec), in one file.
--
--   Part 0  hf_view_users with admin rows ("UserType" / "AdminId")
--           - skipped if the view already has the "UserType" column
--   Part 1  Family PBL Excel report: admin panel accounts can download
--   Part 2  HEM Sampark: read before quiz + daily feedback
--   Part 3  Value certificate: new / old pattern setting
--   Part 4  Hide the Congratulations and Inventory menus (moved to their
--           own portals) - only IsActive = false, nothing deleted
--   Part 5  Database Manager audit log (hf_dbmanager_audit)
--   Part 6  Attendance Mail Trigger schedules (hf_attendance_mail_schedule)
--
-- Safe to run again: every part checks first. No table is dropped or
-- truncated and no rows are deleted. (Part 0 replaces only the VIEW
-- hf_view_users, Part 1 only the FUNCTION; their data is not touched.)
-- Take a database backup first. Run in pgAdmin Query Tool with F5.
-- =====================================================================

-- =====================================================================
-- Part 0: hf_view_users with admin rows
-- =====================================================================
DO $do$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_schema = 'public' AND table_name = 'hf_view_users'
                 AND column_name = 'UserType') THEN
        RAISE NOTICE 'Part 0: hf_view_users already has "UserType" - skipped';
        RETURN;
    END IF;

    DROP VIEW IF EXISTS public.hf_view_users;

    EXECUTE $v$
CREATE VIEW public.hf_view_users
 AS
 SELECT u.userid,
    u.firstname,
    u.lastname,
    u.gender,
    u.mobileno,
    u.emailid,
    u.addressline1,
    u.addressline2,
    u.addressline3,
    u.pincode,
    u.photourl,
    u.isactive,
    u.createdby,
    u.createddate,
    u.modifiedby,
    u.modifieddate,
    u.aspnetuserid,
    u.registerfrom,
    au.username,
    u.password_,
    u.languagepreference,
    COALESCE(r.user_roles, ''::text) AS "UserRoles",
    COALESCE(r.user_role_ids, ''::text) AS "UserRolesId",
    'User'::text AS "UserType",
    NULL::bigint AS "AdminId"
   FROM users u
     JOIN aspnetusers au ON au.id::text = u.aspnetuserid::text
     LEFT JOIN ( SELECT ur.userid,
            string_agg(ar."Name"::text, ', '::text) AS user_roles,
            string_agg(ar.id::text, ', '::text) AS user_role_ids
           FROM aspnetuserroles ur
             LEFT JOIN aspnetroles ar ON ar.id::text = ur.roleid::text
          GROUP BY ur.userid) r ON r.userid::text = au.id::text
UNION ALL
 SELECT a."Id"::integer AS userid,
    a."FirstName",
    a."LastName",
    NULL,
    a."MobileNo",
    a."Email",
    a."Address",
    a."City",
    a."State",
    a."PinCode",
    a."ProfileImage",
    CASE WHEN a."IsActive" THEN B'1' ELSE B'0' END,
    0,
    a."CreatedOn",
    NULL,
    a."UpdatedOn",
    a."IdentityUserId",
    'Admin Panel',
    au.username,
    NULL,
    NULL,
    CASE WHEN a."IsSuperAdmin" THEN 'Super Admin'
         ELSE COALESCE(NULLIF(a."RoleName", ''), 'Admin') END::text,
    COALESCE(ar.id::text, ''::text),
    'Admin'::text,
    a."Id"
   FROM "Admins" a
     LEFT JOIN aspnetusers au ON au.id::text = a."IdentityUserId"::text
     LEFT JOIN aspnetroles ar ON ar."Name"::text = COALESCE(NULLIF(a."RoleName", ''), 'Admin')::text
  WHERE a."IsDeleted" = false;
$v$;

    ALTER VIEW public.hf_view_users OWNER TO postgres;
    RAISE NOTICE 'Part 0: hf_view_users created with admin rows';
END
$do$;

-- =====================================================================
-- Part 1: Family PBL Excel report - admin panel accounts
-- (from RunOnce_FamilyPblReport_AdminAccess_2026_12_16.sql)
-- =====================================================================
-- =====================================================================
-- Family PBL Excel report (hf_sp_getaffiliatewiseindividualproject)
-- Lets admin-panel accounts ("Admins" table) download it too.
--
-- Why: hf_view_users now holds users rows ("UserType" = 'User') and
-- admin rows ("UserType" = 'Admin'). An admin's Id can be the same number
-- as some user's userid, so looking up the role by userid alone picked a
-- random row. The function now gets a 3rd parameter p_usertype
-- ('User' or 'Admin') and reads the role only from that kind of row.
-- Admin-panel accounts get the same full access as HF_ADMIN / WJ_ADMIN.
--
-- The old 2-parameter function is dropped and created again with 3
-- parameters (a function only, no table or data is touched). Without the
-- drop, PostgreSQL would keep both versions and 2-argument calls would
-- fail as "ambiguous". p_usertype defaults to 'User', so any old
-- 2-argument call still works as before.
--
-- Deploy the new ReportController.cs together with this script.
-- Needs hf_view_users with the "UserType" column.
-- =====================================================================

BEGIN;

DROP FUNCTION IF EXISTS public.hf_sp_getaffiliatewiseindividualproject(integer, character varying);

CREATE OR REPLACE FUNCTION public.hf_sp_getaffiliatewiseindividualproject(
	p_userid integer,
	p_filterparameter character varying DEFAULT 'A'::character varying,
	p_usertype character varying DEFAULT 'User'::character varying)
    RETURNS TABLE(affiliateid integer, filelink text, affiliatename character varying, studentid integer, student_name character varying, standard character varying, instituteid integer, institutename character varying, maincoursename character varying, coursename character varying, topicname character varying, activity_type character varying, points numeric, activity_date timestamp without time zone)
    LANGUAGE 'plpgsql'
    COST 100
    VOLATILE PARALLEL UNSAFE
    ROWS 1000

AS $BODY$
DECLARE
    v_filter VARCHAR(10);
    v_UserRole VARCHAR(200);
    v_RefCode VARCHAR(50);
    v_UserType VARCHAR(10);
    v_IsPanelAdmin BOOLEAN := FALSE;
BEGIN
    v_filter := COALESCE(NULLIF(p_filterparameter, ''), 'A');
    v_UserType := CASE WHEN p_usertype ILIKE 'Admin' THEN 'Admin' ELSE 'User' END;

    -- Step 1: Get user role from the right kind of row (users row or admin row)
    SELECT "UserRoles" INTO v_UserRole
    FROM hf_view_users
    WHERE userid = p_userid
      AND "UserType" = v_UserType
    LIMIT 1;

    -- Admin-panel account (active, not deleted) = full access like HF_ADMIN
    IF v_UserType = 'Admin' AND v_UserRole IS NOT NULL THEN
        v_IsPanelAdmin := TRUE;
    END IF;

    -- Step 2: Get referral code if Affiliate
    IF v_UserRole ILIKE '%Affiliate%' THEN
        SELECT referralcode INTO v_RefCode FROM wj_referralcodes WHERE userid = p_userid;
    END IF;

    RETURN QUERY
    SELECT
        r.userid AS affiliateid,
        CASE
            WHEN u.filelink ILIKE '%core.windows.net%' THEN
                REPLACE(u.filelink, '\\rrwstorage.file.core.windows.net\websitesdata\HEMVIRTUE\hemvirtues.com\wwwroot', 'https://www.hemvirtues.in')
            WHEN u.filelink ILIKE '/Uploads%' THEN
                'https://www.hemvirtues.in' || u.filelink
            WHEN u.filelink ILIKE 'Uploads%' THEN
                'https://www.hemvirtues.in/' || u.filelink
            ELSE
                u.filelink
        END::TEXT AS filelink,
        CONCAT(a.firstname, ' ', a.lastname)::VARCHAR AS affiliatename,
        l.studentid,
        l.student_name::VARCHAR,
        l.standard::VARCHAR,
        l.instituteid,
        l.institutename::VARCHAR,
        l.maincoursename::VARCHAR,
        l.coursename::VARCHAR,
        'Family PBL'::VARCHAR AS topicname,
        'Family PBL'::VARCHAR AS activity_type,
        CAST(l.points AS NUMERIC),
        l.activity_date
    FROM hf_view_studentactivitylog l
    LEFT JOIN wj_institutes AS i ON l.instituteid = i.instituteid AND i.institutetype = 'School'
    LEFT JOIN wj_referralcodes AS r ON i.referralcode = r.referralcode
    LEFT JOIN users AS a ON r.userid = a.userid
    INNER JOIN hf_uploadanubhuti AS u ON l.studentid = u.iscreatedby AND l.coursename = u.coursename
    WHERE l.activity_type = 'Family PBL'
      AND (
          -- Admin / Management roles, and admin-panel accounts
          (
              (v_IsPanelAdmin OR v_UserRole ILIKE '%HF_ADMIN%' OR v_UserRole ILIKE '%WJ_ADMIN%' OR v_UserRole ILIKE '%HF_MANAGEMENT%')
              AND (v_filter = 'A' OR (v_filter = 'F' AND EXISTS (SELECT 1 FROM hf_tbl_affliatefocusedlist WHERE institute_id = i.instituteid)))
          )
          -- Volunteer role
          OR
          (
              v_UserType = 'User'
              AND v_UserRole ILIKE '%volunteer%'
              AND i.instituteid IN (SELECT vsa."InstituteId"
                                    FROM "VolunteerInstituteMappings" vsa
                                    WHERE vsa."VolunteerId" = p_userid)
              AND (v_filter = 'A' OR (v_filter = 'F' AND EXISTS (SELECT 1 FROM hf_tbl_affliatefocusedlist WHERE institute_id = i.instituteid)))
          )
          -- Affiliate role
          OR
          (
              v_UserType = 'User'
              AND v_UserRole ILIKE '%Affiliate%'
              AND r.userid = p_userid
              AND (v_filter = 'A' OR (v_filter = 'F' AND EXISTS (SELECT 1 FROM hf_tbl_affliatefocusedlist WHERE institute_id = i.instituteid)))
          )
      );
END;
$BODY$;

ALTER FUNCTION public.hf_sp_getaffiliatewiseindividualproject(integer, character varying, character varying)
    OWNER TO postgres;

COMMIT;

-- =====================================================================
-- Part 2: HEM Sampark read + daily feedback
-- (from RunOnce_HemSampark_ReadFeedback_2026_12_19.sql)
-- =====================================================================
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

-- =====================================================================
-- Part 3: Value certificate pattern
-- (from RunOnce_CertificatePattern_2026_12_22.sql)
-- =====================================================================
BEGIN;

-- Value certificate: choose the old (uploaded design) or new (automatic) pattern.
-- Run once. Safe to run again. Nothing existing is changed or deleted.
-- Without this table every certificate uses the new (automatic) pattern.

CREATE TABLE IF NOT EXISTS public.hf_certificate_pattern (
    id            serial PRIMARY KEY,
    course_id     integer      NOT NULL DEFAULT 0,   -- 0 = default for every course
    institute_id  integer      NOT NULL DEFAULT 0,   -- 0 = every school
    pattern       varchar(10)  NOT NULL DEFAULT 'new' CHECK (pattern IN ('new', 'old')),
    updated_at    timestamp    NOT NULL DEFAULT now(),
    updated_by    varchar(150),
    CONSTRAINT ux_hf_certificate_pattern UNIQUE (course_id, institute_id)
);

SELECT 'hf_certificate_pattern' AS check_item,
       CASE WHEN to_regclass('public.hf_certificate_pattern') IS NOT NULL THEN 'OK' ELSE 'MISSING' END AS status;

COMMIT;

-- =====================================================================
-- Part 4: hide the moved Congratulations / Inventory menus
-- (from Optional_HideMovedMenus_2026_12_22.sql)
-- =====================================================================
BEGIN;

-- OPTIONAL, run by hand when you want: hides the Congratulations and Inventory
-- menus in HemFoundation, because these two modules are now separate portals.
-- Nothing is deleted: the menus are only turned off (IsActive = false) and the
-- old congratulation_* and inv_* tables and their data stay as they are.
-- To show them again: run the same UPDATE with "IsActive" = true.
-- (If you keep the menus, they open the new portal when
--  MovedModules:CongratulationsUrl / MovedModules:InventoryUrl are set in appsettings.json.)

UPDATE public."Menus"
SET "IsActive" = false
WHERE NOT "IsDeleted" AND "IsActive"
  AND (lower(coalesce("RouteUrl", '')) LIKE '/congratulations%'
       OR lower(coalesce("RouteUrl", '')) LIKE '/inventory%'
       OR (lower(coalesce("MenuName", '')) = 'inventory management' AND "ParentId" IS NULL));

SELECT "Id", "MenuName", "RouteUrl", "IsActive"
FROM public."Menus"
WHERE lower(coalesce("RouteUrl", '')) LIKE '/congratulations%'
   OR lower(coalesce("RouteUrl", '')) LIKE '/inventory%'
   OR lower(coalesce("MenuName", '')) = 'inventory management';

COMMIT;

-- =====================================================================
-- Part 5: Database Manager audit log
-- (from RunOnce_DbManagerAudit_2026_12_29.sql)
-- =====================================================================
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

-- =====================================================================
-- Part 6: Attendance Mail Trigger
-- (from RunOnce_AttendanceMail_2026_12_29.sql)
-- =====================================================================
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

-- =====================================================================
-- Checks: every row should say OK
-- =====================================================================
SELECT 'hf_view_users has UserType' AS item,
       CASE WHEN EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema='public' AND table_name='hf_view_users' AND column_name='UserType') THEN 'OK' ELSE 'MISSING' END AS status
UNION ALL SELECT 'report function (3 parameters)',
       CASE WHEN EXISTS (SELECT 1 FROM pg_proc WHERE proname='hf_sp_getaffiliatewiseindividualproject' AND pronargs=3) THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'hemsampark_read', CASE WHEN to_regclass('public.hemsampark_read') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'hemsampark_feedback', CASE WHEN to_regclass('public.hemsampark_feedback') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'hf_certificate_pattern', CASE WHEN to_regclass('public.hf_certificate_pattern') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'hf_dbmanager_audit', CASE WHEN to_regclass('public.hf_dbmanager_audit') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL SELECT 'hf_attendance_mail_schedule', CASE WHEN to_regclass('public.hf_attendance_mail_schedule') IS NOT NULL THEN 'OK' ELSE 'MISSING' END;
