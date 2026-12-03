-- =============================================================================
-- HEM Virtues - Inventory Management module (run once, 5 Dec 2026)
--
-- Creates the inventory tables (all start with inv_), one default store
-- location, the "Inventory Management" menu with its 14 sub-menus, and full
-- rights on them for the Admin role.
--
-- Safe to run more than once: every table/index uses IF NOT EXISTS, menus and
-- rights are added only when missing. Nothing is dropped, truncated, deleted
-- or changed in any existing table.
-- =============================================================================

BEGIN;

-- -----------------------------------------------------------------------------
-- 1. Masters
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.inv_categories (
    id          serial PRIMARY KEY,
    name        varchar(100) NOT NULL,
    is_active   boolean NOT NULL DEFAULT true,
    created_at  timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by  varchar(150)
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_inv_categories_name ON public.inv_categories (lower(name));

CREATE TABLE IF NOT EXISTS public.inv_locations (
    id          serial PRIMARY KEY,
    name        varchar(150) NOT NULL,
    kind        varchar(30)  NOT NULL DEFAULT 'Location',   -- Store / Department / Branch / Location
    is_default  boolean NOT NULL DEFAULT false,
    is_active   boolean NOT NULL DEFAULT true,
    created_at  timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by  varchar(150)
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_inv_locations_name ON public.inv_locations (lower(name));

CREATE TABLE IF NOT EXISTS public.inv_vendors (
    id          serial PRIMARY KEY,
    name        varchar(200) NOT NULL,
    contact     varchar(150),
    phone       varchar(30),
    email       varchar(150),
    gstin       varchar(30),
    address     varchar(500),
    is_active   boolean NOT NULL DEFAULT true,
    created_at  timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by  varchar(150)
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_inv_vendors_name ON public.inv_vendors (lower(name));

-- -----------------------------------------------------------------------------
-- 2. Items and stock
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.inv_items (
    id            serial PRIMARY KEY,
    item_code     varchar(50)  NOT NULL,
    name          varchar(200) NOT NULL,
    category_id   integer REFERENCES public.inv_categories(id),
    unit          varchar(30)  NOT NULL DEFAULT 'Nos',
    description   varchar(1000),
    image_path    varchar(500),
    is_asset      boolean NOT NULL DEFAULT false,         -- laptop, tablet, mobile, printer ... (tracked one by one)
    opening_stock numeric(14,2) NOT NULL DEFAULT 0,
    min_stock     numeric(14,2) NOT NULL DEFAULT 0,       -- low stock alert quantity
    reorder_qty   numeric(14,2) NOT NULL DEFAULT 0,
    avg_cost      numeric(14,2) NOT NULL DEFAULT 0,       -- weighted average rate, used for stock value
    is_active     boolean NOT NULL DEFAULT true,
    created_at    timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by    varchar(150),
    updated_at    timestamp,
    updated_by    varchar(150),
    CONSTRAINT ck_inv_items_qty CHECK (opening_stock >= 0 AND min_stock >= 0 AND reorder_qty >= 0 AND avg_cost >= 0)
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_inv_items_code ON public.inv_items (lower(item_code));
CREATE INDEX IF NOT EXISTS ix_inv_items_category ON public.inv_items (category_id);

-- Current stock per item and location. Can never go below zero.
CREATE TABLE IF NOT EXISTS public.inv_stock (
    item_id     integer NOT NULL REFERENCES public.inv_items(id),
    location_id integer NOT NULL REFERENCES public.inv_locations(id),
    qty         numeric(14,2) NOT NULL DEFAULT 0,
    updated_at  timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    PRIMARY KEY (item_id, location_id),
    CONSTRAINT ck_inv_stock_not_negative CHECK (qty >= 0)
);

-- Every stock movement (stock ledger). qty is + for stock in, - for stock out.
-- txn_type: OPENING, INWARD, ISSUE, RETURN, DAMAGE, LOST, MISSING, TRANSFER_OUT, TRANSFER_IN, ADJUST_IN, ADJUST_OUT
CREATE TABLE IF NOT EXISTS public.inv_transactions (
    id           bigserial PRIMARY KEY,
    txn_type     varchar(20) NOT NULL,
    item_id      integer NOT NULL REFERENCES public.inv_items(id),
    location_id  integer NOT NULL REFERENCES public.inv_locations(id),
    qty          numeric(14,2) NOT NULL,
    rate         numeric(14,2) NOT NULL DEFAULT 0,
    txn_date     date NOT NULL,
    ref_type     varchar(20),
    ref_id       integer,
    ref_no       varchar(30),
    party        varchar(200),
    remarks      varchar(500),
    created_at   timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by   varchar(150)
);
CREATE INDEX IF NOT EXISTS ix_inv_txn_item_date ON public.inv_transactions (item_id, txn_date, id);
CREATE INDEX IF NOT EXISTS ix_inv_txn_date ON public.inv_transactions (txn_date);

-- -----------------------------------------------------------------------------
-- 3. Purchase and inward
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.inv_purchases (
    id            serial PRIMARY KEY,
    item_id       integer NOT NULL REFERENCES public.inv_items(id),
    vendor_id     integer REFERENCES public.inv_vendors(id),
    qty           numeric(14,2) NOT NULL CHECK (qty > 0),
    unit_price    numeric(14,2) NOT NULL DEFAULT 0 CHECK (unit_price >= 0),
    total_amount  numeric(16,2) NOT NULL DEFAULT 0,
    purchase_date date NOT NULL,
    bill_no       varchar(60),
    bill_path     varchar(500),
    received_qty  numeric(14,2) NOT NULL DEFAULT 0,
    remarks       varchar(500),
    created_at    timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by    varchar(150),
    CONSTRAINT ck_inv_purchases_received CHECK (received_qty >= 0 AND received_qty <= qty)
);
CREATE INDEX IF NOT EXISTS ix_inv_purchases_date ON public.inv_purchases (purchase_date);

CREATE TABLE IF NOT EXISTS public.inv_inwards (
    id           serial PRIMARY KEY,
    purchase_id  integer REFERENCES public.inv_purchases(id),
    item_id      integer NOT NULL REFERENCES public.inv_items(id),
    vendor_id    integer REFERENCES public.inv_vendors(id),
    location_id  integer NOT NULL REFERENCES public.inv_locations(id),
    qty          numeric(14,2) NOT NULL CHECK (qty > 0),
    unit_price   numeric(14,2) NOT NULL DEFAULT 0,
    inward_date  date NOT NULL,
    received_by  varchar(150) NOT NULL,
    challan_no   varchar(60),
    remarks      varchar(500),
    created_at   timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by   varchar(150)
);
CREATE INDEX IF NOT EXISTS ix_inv_inwards_date ON public.inv_inwards (inward_date);

-- -----------------------------------------------------------------------------
-- 4. Issue (outward), return, damage / lost
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.inv_issues (
    id              serial PRIMARY KEY,
    item_id         integer NOT NULL REFERENCES public.inv_items(id),
    location_id     integer NOT NULL REFERENCES public.inv_locations(id),
    asset_id        integer,
    qty             numeric(14,2) NOT NULL CHECK (qty > 0),
    issued_to       varchar(150) NOT NULL,
    issued_to_phone varchar(30),
    department      varchar(150),
    purpose         varchar(300) NOT NULL,
    issue_date      date NOT NULL,
    returnable      boolean NOT NULL DEFAULT true,
    expected_return date,
    returned_qty    numeric(14,2) NOT NULL DEFAULT 0,   -- came back in good condition
    damaged_qty     numeric(14,2) NOT NULL DEFAULT 0,   -- came back damaged
    lost_qty        numeric(14,2) NOT NULL DEFAULT 0,   -- not coming back (lost / missing)
    photo_path      varchar(500),
    remarks         varchar(500),
    created_at      timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by      varchar(150),
    CONSTRAINT ck_inv_issues_settled CHECK (returned_qty >= 0 AND damaged_qty >= 0 AND lost_qty >= 0
                                            AND returned_qty + damaged_qty + lost_qty <= qty)
);
CREATE INDEX IF NOT EXISTS ix_inv_issues_date ON public.inv_issues (issue_date);
CREATE INDEX IF NOT EXISTS ix_inv_issues_person ON public.inv_issues (lower(issued_to));

CREATE TABLE IF NOT EXISTS public.inv_returns (
    id           serial PRIMARY KEY,
    issue_id     integer NOT NULL REFERENCES public.inv_issues(id),
    qty_good     numeric(14,2) NOT NULL DEFAULT 0 CHECK (qty_good >= 0),
    qty_damaged  numeric(14,2) NOT NULL DEFAULT 0 CHECK (qty_damaged >= 0),
    qty_lost     numeric(14,2) NOT NULL DEFAULT 0 CHECK (qty_lost >= 0),
    return_date  date NOT NULL,
    received_by  varchar(150) NOT NULL,
    condition    varchar(300),
    photo_path   varchar(500),
    remarks      varchar(500),
    created_at   timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by   varchar(150),
    CONSTRAINT ck_inv_returns_some CHECK (qty_good + qty_damaged + qty_lost > 0)
);
CREATE INDEX IF NOT EXISTS ix_inv_returns_issue ON public.inv_returns (issue_id);

-- Damaged / missing / lost stock. source = 'Stock' (found in store) or 'Return' (from a person)
CREATE TABLE IF NOT EXISTS public.inv_damages (
    id           serial PRIMARY KEY,
    item_id      integer NOT NULL REFERENCES public.inv_items(id),
    location_id  integer NOT NULL REFERENCES public.inv_locations(id),
    kind         varchar(20) NOT NULL CHECK (kind IN ('Damaged', 'Missing', 'Lost')),
    qty          numeric(14,2) NOT NULL CHECK (qty > 0),
    source       varchar(20) NOT NULL DEFAULT 'Stock',
    issue_id     integer REFERENCES public.inv_issues(id),
    asset_id     integer,
    person       varchar(150),
    report_date  date NOT NULL,
    photo_path   varchar(500),
    remarks      varchar(500),
    created_at   timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by   varchar(150)
);
CREATE INDEX IF NOT EXISTS ix_inv_damages_date ON public.inv_damages (report_date);

-- -----------------------------------------------------------------------------
-- 5. Assets (one row per physical asset)
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.inv_assets (
    id              serial PRIMARY KEY,
    asset_tag       varchar(50) NOT NULL,
    item_id         integer NOT NULL REFERENCES public.inv_items(id),
    serial_no       varchar(100),
    brand           varchar(100),
    model           varchar(100),
    purchase_date   date,
    purchase_price  numeric(14,2),
    warranty_till   date,
    location_id     integer REFERENCES public.inv_locations(id),
    status          varchar(20) NOT NULL DEFAULT 'In Stock',  -- In Stock / Assigned / Damaged / Lost / Retired
    current_holder  varchar(150),
    current_issue_id integer,
    remarks         varchar(500),
    created_at      timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by      varchar(150),
    updated_at      timestamp,
    updated_by      varchar(150)
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_inv_assets_tag ON public.inv_assets (lower(asset_tag));
CREATE UNIQUE INDEX IF NOT EXISTS ux_inv_assets_serial ON public.inv_assets (item_id, lower(serial_no)) WHERE serial_no IS NOT NULL AND serial_no <> '';

CREATE TABLE IF NOT EXISTS public.inv_asset_assignments (
    id             serial PRIMARY KEY,
    asset_id       integer NOT NULL REFERENCES public.inv_assets(id),
    issue_id       integer REFERENCES public.inv_issues(id),
    assigned_to    varchar(150) NOT NULL,
    department     varchar(150),
    assigned_date  date NOT NULL,
    returned_date  date,
    condition_out  varchar(300),
    condition_in   varchar(300),
    photo_out      varchar(500),
    photo_in       varchar(500),
    created_at     timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by     varchar(150)
);
CREATE INDEX IF NOT EXISTS ix_inv_asset_assign_asset ON public.inv_asset_assignments (asset_id);

-- -----------------------------------------------------------------------------
-- 6. Transfer and adjustment
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.inv_transfers (
    id               serial PRIMARY KEY,
    item_id          integer NOT NULL REFERENCES public.inv_items(id),
    from_location_id integer NOT NULL REFERENCES public.inv_locations(id),
    to_location_id   integer NOT NULL REFERENCES public.inv_locations(id),
    qty              numeric(14,2) NOT NULL CHECK (qty > 0),
    transfer_date    date NOT NULL,
    remarks          varchar(500),
    created_at       timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by       varchar(150),
    CONSTRAINT ck_inv_transfers_places CHECK (from_location_id <> to_location_id)
);

CREATE TABLE IF NOT EXISTS public.inv_adjustments (
    id              serial PRIMARY KEY,
    item_id         integer NOT NULL REFERENCES public.inv_items(id),
    location_id     integer NOT NULL REFERENCES public.inv_locations(id),
    system_qty      numeric(14,2) NOT NULL,
    physical_qty    numeric(14,2) NOT NULL CHECK (physical_qty >= 0),
    difference      numeric(14,2) NOT NULL,
    reason          varchar(300) NOT NULL,
    adjust_date     date NOT NULL,
    created_at      timestamp NOT NULL DEFAULT (now() AT TIME ZONE 'Asia/Kolkata'),
    created_by      varchar(150)
);

-- -----------------------------------------------------------------------------
-- 7. Starting data: one default store, a few categories
-- -----------------------------------------------------------------------------
INSERT INTO public.inv_locations (name, kind, is_default, created_by)
SELECT 'Main Store', 'Store', true, 'setup'
WHERE NOT EXISTS (SELECT 1 FROM public.inv_locations);

INSERT INTO public.inv_categories (name, created_by)
SELECT c, 'setup'
FROM (VALUES ('Stationery'), ('Electronics'), ('IT Assets'), ('Furniture'), ('Books & Kits'), ('Others')) v(c)
WHERE NOT EXISTS (SELECT 1 FROM public.inv_categories);

-- -----------------------------------------------------------------------------
-- 8. Menu: "Inventory Management" with sub-menus, rights for the Admin role
--    (change who sees what later on the Role rights page)
-- -----------------------------------------------------------------------------
INSERT INTO public."Menus" ("ParentId", "MenuName", "Controller", "Action", "RouteUrl", "Icon",
                            "DisplayOrder", "MenuType", "PortalType", "IsVisible", "IsActive", "IsDeleted", "CreatedOn")
SELECT NULL, 'Inventory Management', 'Inventory', 'Dashboard', '/Inventory', 'bi bi-box-seam', 74, 0, 1, true, true, false, now()
WHERE NOT EXISTS (SELECT 1 FROM public."Menus" WHERE NOT "IsDeleted" AND "ParentId" IS NULL
                  AND lower(coalesce("RouteUrl", '')) = '/inventory');

INSERT INTO public."Menus" ("ParentId", "MenuName", "Controller", "Action", "RouteUrl", "Icon",
                            "DisplayOrder", "MenuType", "PortalType", "IsVisible", "IsActive", "IsDeleted", "CreatedOn")
SELECT p."Id", s.name, 'Inventory', s.act, '/Inventory/' || s.act, s.icon, s.ord, 1, 1, true, true, false, now()
FROM (VALUES
        ('Inventory Dashboard',    'Dashboard',   'bi bi-speedometer2',          1),
        ('Item Master',            'Items',       'bi bi-box',                   2),
        ('Stock Purchase',         'Purchases',   'bi bi-cart-plus',             3),
        ('Stock Inward',           'Inward',      'bi bi-box-arrow-in-down',     4),
        ('Stock Outward / Issue',  'Issue',       'bi bi-box-arrow-up',          5),
        ('Stock Return',           'Returns',     'bi bi-arrow-counterclockwise',6),
        ('Pending Items',          'Pending',     'bi bi-hourglass-split',       7),
        ('Damaged / Lost Items',   'Damage',      'bi bi-exclamation-octagon',   8),
        ('Asset Tracking',         'Assets',      'bi bi-laptop',                9),
        ('Stock Transfer',         'Transfers',   'bi bi-arrow-left-right',     10),
        ('Stock Adjustment',       'Adjustments', 'bi bi-sliders2',             11),
        ('Low Stock Alerts',       'LowStock',    'bi bi-bell',                 12),
        ('Inventory Reports',      'Reports',     'bi bi-file-earmark-bar-graph',13),
        ('Vendors & Locations',    'Masters',     'bi bi-shop',                 14)
     ) AS s(name, act, icon, ord)
JOIN LATERAL (SELECT "Id" FROM public."Menus" WHERE NOT "IsDeleted" AND "ParentId" IS NULL
              AND lower(coalesce("RouteUrl", '')) = '/inventory' ORDER BY "Id" LIMIT 1) p ON true
WHERE NOT EXISTS (SELECT 1 FROM public."Menus" x WHERE NOT x."IsDeleted"
                  AND lower(coalesce(x."RouteUrl", '')) = lower('/Inventory/' || s.act));

INSERT INTO public."RoleMenuRights" ("RoleId", "MenuId", "CanView", "CanAdd", "CanEdit", "CanDelete",
                                     "CanExport", "CanPrint", "IsActive", "IsDeleted", "CreatedOn")
SELECT r.id, m."Id", true, true, true, true, true, true, true, false, now()
FROM public.aspnetroles r
JOIN public."Menus" m ON NOT m."IsDeleted" AND lower(coalesce(m."RouteUrl", '')) LIKE '/inventory%'
WHERE r."Name" = 'Admin'
  AND NOT EXISTS (SELECT 1 FROM public."RoleMenuRights" rr WHERE rr."RoleId" = r.id AND rr."MenuId" = m."Id");

COMMIT;

-- -----------------------------------------------------------------------------
-- 9. Check (every row should say OK)
-- -----------------------------------------------------------------------------
SELECT 'Inventory tables (14)' AS item,
       CASE WHEN count(*) = 14 THEN 'OK' ELSE 'MISSING: ' || (14 - count(*))::text END AS status
FROM information_schema.tables
WHERE table_schema = 'public' AND table_name IN ('inv_categories','inv_locations','inv_vendors','inv_items','inv_stock',
      'inv_transactions','inv_purchases','inv_inwards','inv_issues','inv_returns','inv_damages','inv_assets',
      'inv_asset_assignments','inv_transfers')
UNION ALL
SELECT 'Adjustment table', CASE WHEN to_regclass('public.inv_adjustments') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
UNION ALL
SELECT 'Default store location', CASE WHEN EXISTS (SELECT 1 FROM public.inv_locations WHERE is_default) THEN 'OK' ELSE 'MISSING' END
UNION ALL
SELECT 'Inventory menus (1 + 14)',
       CASE WHEN count(*) >= 15 THEN 'OK' ELSE 'MISSING: found ' || count(*)::text END
FROM public."Menus" WHERE NOT "IsDeleted" AND lower(coalesce("RouteUrl", '')) LIKE '/inventory%'
UNION ALL
SELECT 'Admin rights on inventory menus',
       CASE WHEN count(*) >= 15 THEN 'OK' ELSE 'MISSING (no Admin role?): found ' || count(*)::text END
FROM public."RoleMenuRights" rr
JOIN public.aspnetroles r ON r.id = rr."RoleId" AND r."Name" = 'Admin'
JOIN public."Menus" m ON m."Id" = rr."MenuId" AND NOT m."IsDeleted"
WHERE lower(coalesce(m."RouteUrl", '')) LIKE '/inventory%';
