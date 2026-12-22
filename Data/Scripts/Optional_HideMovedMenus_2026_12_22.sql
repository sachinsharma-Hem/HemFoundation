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
