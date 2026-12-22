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
