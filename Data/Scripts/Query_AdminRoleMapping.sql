-- =============================================================================
-- Admin panel: role → menu mapping (READ ONLY, only SELECT queries)
--
-- How an admin gets a role and menus:
--   "Admins"."RoleName"  (text, role NAME; empty = "Admin"; IsSuperAdmin = all)
--        │  matched by name
--        ▼
--   aspnetroles ("Name", id)
--        │  aspnetroles.id = "RoleMenuRights"."RoleId"
--        ▼
--   "RoleMenuRights" (RoleId, MenuId, CanView/Add/Edit/Delete/Export/Print)
--        │  "RoleMenuRights"."MenuId" = "Menus"."Id"
--        ▼
--   "Menus" (MenuName, ParentId, RouteUrl, PortalType, DisplayOrder)
--
-- Login: "Admins"."IdentityUserId" = aspnetusers.id (email + password).
-- aspnetuserroles is NOT used for admin accounts (only for portal users:
-- school, teacher, student, affiliate, parent).
-- Super admin (IsSuperAdmin = true): sees every menu that ANY role has.
-- =============================================================================


-- 1) Every admin account with its role (what the login uses)
SELECT a."Id"                                   AS admin_id,
       trim(concat_ws(' ', a."FirstName", a."LastName")) AS admin_name,
       a."Email",
       CASE WHEN a."IsSuperAdmin" THEN 'Super admin (all menus)'
            ELSE coalesce(nullif(a."RoleName", ''), 'Admin') END AS role_used_at_login,
       r.id                                     AS aspnetrole_id,
       CASE WHEN a."IsSuperAdmin" THEN 'n/a'
            WHEN r.id IS NULL THEN 'ROLE NOT FOUND in aspnetroles -> login falls back to Admin'
            ELSE 'OK' END                       AS role_check,
       a."IsActive", a."IsDeleted",
       u.username                               AS login_user
FROM "Admins" a
LEFT JOIN aspnetroles r ON r."Name" = coalesce(nullif(a."RoleName", ''), 'Admin')
LEFT JOIN aspnetusers u ON u.id = a."IdentityUserId"
ORDER BY a."IsDeleted", a."IsSuperAdmin" DESC, role_used_at_login, admin_name;


-- 2) Each role → its menus and rights (Role Management → Rights)
SELECT r."Name"                                 AS role_name,
       coalesce(p."MenuName", '(top level)')    AS parent_menu,
       m."MenuName"                             AS menu,
       coalesce(m."RouteUrl", '/' || m."Controller" || '/' || coalesce(m."Action", 'Index')) AS url,
       rm."CanView", rm."CanAdd", rm."CanEdit", rm."CanDelete", rm."CanExport", rm."CanPrint",
       m."IsActive" AND rm."IsActive"           AS active
FROM "RoleMenuRights" rm
JOIN aspnetroles r   ON r.id = rm."RoleId"
JOIN "Menus" m       ON m."Id" = rm."MenuId" AND NOT m."IsDeleted"
LEFT JOIN "Menus" p  ON p."Id" = m."ParentId"
WHERE NOT rm."IsDeleted"
ORDER BY r."Name", p."DisplayOrder" NULLS FIRST, m."DisplayOrder", m."Id";


-- 3) One admin → exactly the sidebar menus they get at login
--    (change the e-mail on the last line)
WITH me AS (
    SELECT a."Id", a."IsSuperAdmin", coalesce(nullif(a."RoleName", ''), 'Admin') AS role_name
    FROM "Admins" a
    WHERE NOT a."IsDeleted" AND lower(a."Email") = lower('admin@example.com')
)
SELECT me.role_name, coalesce(p."MenuName", '(top level)') AS parent_menu, m."MenuName" AS menu,
       coalesce(m."RouteUrl", '/' || m."Controller" || '/' || coalesce(m."Action", 'Index')) AS url
FROM me
JOIN "Menus" m ON m."IsActive" AND NOT m."IsDeleted"
LEFT JOIN "Menus" p ON p."Id" = m."ParentId"
WHERE EXISTS (SELECT 1 FROM "RoleMenuRights" rm
              JOIN aspnetroles r ON r.id = rm."RoleId"
              WHERE rm."MenuId" = m."Id" AND rm."CanView" AND rm."IsActive" AND NOT rm."IsDeleted"
                AND (me."IsSuperAdmin" OR r."Name" = me.role_name))
ORDER BY p."DisplayOrder" NULLS FIRST, m."DisplayOrder", m."Id";


-- 4) Summary: per role, how many admin accounts and how many menus
SELECT r."Name" AS role_name,
       (SELECT count(*) FROM "Admins" a
         WHERE NOT a."IsDeleted" AND NOT a."IsSuperAdmin"
           AND coalesce(nullif(a."RoleName", ''), 'Admin') = r."Name") AS admin_accounts,
       (SELECT count(*) FROM aspnetuserroles ur WHERE ur.roleid = r.id)  AS portal_users,
       (SELECT count(*) FROM "RoleMenuRights" rm JOIN "Menus" m ON m."Id" = rm."MenuId"
         WHERE rm."RoleId" = r.id AND rm."CanView" AND rm."IsActive" AND NOT rm."IsDeleted"
           AND m."IsActive" AND NOT m."IsDeleted")                        AS menus_given,
       (SELECT d."RedirectUrl" FROM "RoleDashboardMappings" d
         WHERE d."RoleName" = r."Name" AND d."IsActive" LIMIT 1)          AS portal_dashboard_url
FROM aspnetroles r
ORDER BY admin_accounts DESC, r."Name";
