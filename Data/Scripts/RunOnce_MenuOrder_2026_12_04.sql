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
