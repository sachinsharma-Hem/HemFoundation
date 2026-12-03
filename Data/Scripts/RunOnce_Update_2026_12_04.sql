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
