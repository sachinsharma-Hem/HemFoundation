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
