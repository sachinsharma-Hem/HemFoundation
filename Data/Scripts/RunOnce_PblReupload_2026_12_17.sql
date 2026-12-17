-- =============================================================================
-- HEM Virtues - run once (17 Dec 2026)
-- PBL re-upload: schools (Group PBL) and students (Individual / Family PBL) can
-- upload their work again after files were lost on the server. Each re-upload
-- is written here, and Project Evaluation highlights the record until it is
-- evaluated again.
--
-- Safe to run more than once. Only creates a NEW table and indexes.
-- Nothing is dropped, truncated or deleted, and no existing row is changed.
-- Re-upload works without this script; only the highlight needs it.
-- =============================================================================

BEGIN;

CREATE TABLE IF NOT EXISTS public.hf_pbl_reupload (
    id             bigserial PRIMARY KEY,
    project_type   varchar(30)  NOT NULL,   -- group-pbl, individual-projects, family-projects
    project_id     integer      NOT NULL,   -- creativityactivitessubmission2021.submissionid /
                                            -- hf_tbl_uploadindividualproject.id / hf_uploadanubhuti.id
    institute_id   integer,
    student_id     integer,
    reuploaded_by  integer,                 -- users.userid / institute id of the uploader
    old_file       text,                    -- file (or image) link before the re-upload
    new_file       text,
    old_video      text,                    -- Group PBL only
    new_video      text,
    reuploaded_on  timestamp    NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata')
);

CREATE INDEX IF NOT EXISTS ix_hf_pbl_reupload_project
    ON public.hf_pbl_reupload (project_type, project_id, reuploaded_on DESC);

COMMIT;

-- Check: should return 1
SELECT count(*) AS hf_pbl_reupload_exists
FROM information_schema.tables
WHERE table_schema = 'public' AND table_name = 'hf_pbl_reupload';
