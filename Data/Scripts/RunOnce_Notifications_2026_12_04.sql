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
