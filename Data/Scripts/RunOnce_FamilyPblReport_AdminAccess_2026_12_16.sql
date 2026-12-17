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
