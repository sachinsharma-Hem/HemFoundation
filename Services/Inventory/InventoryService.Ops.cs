using Dapper;
using System.Data;

namespace HemFoundation.Services.Inventory
{
    public partial class InventoryService
    {
        private class IssueRow
        {
            public int ItemId { get; set; }
            public int LocationId { get; set; }
            public int? AssetId { get; set; }
            public decimal Qty { get; set; }
            public decimal Returned { get; set; }
            public decimal Damaged { get; set; }
            public decimal Lost { get; set; }
            public bool Returnable { get; set; }
            public DateTime IssueDate { get; set; }
            public string IssuedTo { get; set; } = "";
        }

        private async Task<T> InTxAsync<T>(Func<IDbConnection, IDbTransaction, Task<T>> work)
        {
            await using var c = Conn();
            await c.OpenAsync();
            await using var tx = await c.BeginTransactionAsync();
            try
            {
                var r = await work(c, tx);
                await tx.CommitAsync();
                return r;
            }
            catch (Npgsql.PostgresException ex) when (ex.SqlState == "23505")
            {
                await tx.RollbackAsync();
                throw new InvError("This entry already exists (same name / code / serial number).");
            }
            catch (Npgsql.PostgresException ex) when (ex.SqlState == "23514")
            {
                await tx.RollbackAsync();
                _logger.LogWarning(ex, "Inventory check failed");
                throw new InvError("Not enough stock or the quantities do not match. Please refresh and try again.");
            }
        }

        // ==================================================================
        // Masters: categories, vendors, locations
        // ==================================================================
        private static readonly Dictionary<string, string> MasterTables = new()
        {
            ["categories"] = "inv_categories",
            ["vendors"] = "inv_vendors",
            ["locations"] = "inv_locations",
        };

        public async Task<IEnumerable<dynamic>> MastersAsync(string kind, bool activeOnly)
        {
            Need(MasterTables.TryGetValue(kind, out var table), "Unknown list.");
            await using var c = Conn();
            string extra = kind switch
            {
                "categories" => ", (SELECT count(*) FROM public.inv_items i WHERE i.category_id = m.id)::int AS items",
                "locations" => ", (SELECT coalesce(sum(s.qty),0) FROM public.inv_stock s WHERE s.location_id = m.id) AS stock",
                _ => ", (SELECT count(*) FROM public.inv_purchases p WHERE p.vendor_id = m.id)::int AS purchases"
            };
            return await c.QueryAsync($"SELECT m.*{extra} FROM public.{table} m {(activeOnly ? "WHERE m.is_active" : "")} ORDER BY {(kind == "locations" ? "m.is_default DESC, " : "")}m.name");
        }

        public async Task<int> SaveMasterAsync(string kind, int? id, InvMasterDto d, string by)
        {
            Need(MasterTables.ContainsKey(kind), "Unknown list.");
            string name = Clean(d.Name, kind == "vendors" ? 200 : 150, "the name", true);
            return await InTxAsync(async (c, tx) =>
            {
                if (kind == "categories")
                {
                    if (id is > 0)
                    {
                        Need(await c.ExecuteAsync("UPDATE public.inv_categories SET name=@name, is_active=coalesce(@active,is_active) WHERE id=@id",
                            new { name, active = d.IsActive, id }, tx) == 1, "Category not found.");
                        return id.Value;
                    }
                    return await c.ExecuteScalarAsync<int>("INSERT INTO public.inv_categories (name, created_by) VALUES (@name, @by) RETURNING id", new { name, by }, tx);
                }
                if (kind == "locations")
                {
                    string k = Clean(d.Kind, 30, "type");
                    if (!new[] { "Store", "Department", "Branch", "Location" }.Contains(k)) k = "Location";
                    int newId;
                    if (id is > 0)
                    {
                        if (d.IsActive == false)
                            Need(await c.ExecuteScalarAsync<decimal>("SELECT coalesce(sum(qty),0) FROM public.inv_stock WHERE location_id=@id", new { id }, tx) == 0,
                                "This location still has stock. Transfer it to another place first.");
                        Need(await c.ExecuteAsync("UPDATE public.inv_locations SET name=@name, kind=@k, is_active=coalesce(@active,is_active) WHERE id=@id",
                            new { name, k, active = d.IsActive, id }, tx) == 1, "Location not found.");
                        newId = id.Value;
                    }
                    else newId = await c.ExecuteScalarAsync<int>("INSERT INTO public.inv_locations (name, kind, created_by) VALUES (@name, @k, @by) RETURNING id", new { name, k, by }, tx);
                    if (d.IsDefault == true)
                    {
                        await c.ExecuteAsync("UPDATE public.inv_locations SET is_default = (id = @newId) WHERE is_default OR id = @newId", new { newId }, tx);
                        await c.ExecuteAsync("UPDATE public.inv_locations SET is_active = true WHERE id = @newId", new { newId }, tx);
                    }
                    return newId;
                }
                var v = new
                {
                    name,
                    contact = Clean(d.Contact, 150, "contact person"),
                    phone = Clean(d.Phone, 30, "phone"),
                    email = Clean(d.Email, 150, "email"),
                    gstin = Clean(d.Gstin, 30, "GSTIN"),
                    address = Clean(d.Address, 500, "address"),
                    active = d.IsActive,
                    id,
                    by
                };
                if (id is > 0)
                {
                    Need(await c.ExecuteAsync(@"UPDATE public.inv_vendors SET name=@name, contact=@contact, phone=@phone, email=@email, gstin=@gstin,
                            address=@address, is_active=coalesce(@active,is_active) WHERE id=@id", v, tx) == 1, "Vendor not found.");
                    return id.Value;
                }
                return await c.ExecuteScalarAsync<int>(@"INSERT INTO public.inv_vendors (name, contact, phone, email, gstin, address, created_by)
                        VALUES (@name, @contact, @phone, @email, @gstin, @address, @by) RETURNING id", v, tx);
            });
        }

        // ==================================================================
        // Items
        // ==================================================================
        private const string StockStatusSql = @"CASE WHEN coalesce(s.qty,0) <= 0 THEN 'Out of stock'
                                                     WHEN i.min_stock > 0 AND coalesce(s.qty,0) <= i.min_stock THEN 'Low stock'
                                                     ELSE 'In stock' END";

        public Task<Page<dynamic>> ItemsAsync(InvListQuery q)
        {
            string sql = $@"
                SELECT i.id, i.item_code, i.name, i.unit, i.description, i.image_path, i.is_asset, i.is_active,
                       i.opening_stock, i.min_stock, i.reorder_qty, i.avg_cost, i.category_id, coalesce(c.name,'') AS category,
                       coalesce(s.qty,0) AS available, round(coalesce(s.qty,0) * i.avg_cost, 2) AS value,
                       {StockStatusSql} AS stock_status, i.created_at, i.created_by
                FROM public.inv_items i
                LEFT JOIN public.inv_categories c ON c.id = i.category_id
                LEFT JOIN (SELECT item_id, sum(qty) qty FROM public.inv_stock GROUP BY item_id) s ON s.item_id = i.id
                WHERE (@q = '' OR i.name ILIKE '%'||@q||'%' OR i.item_code ILIKE '%'||@q||'%' OR coalesce(i.description,'') ILIKE '%'||@q||'%')
                  AND (@cat IS NULL OR i.category_id = @cat)
                  AND (@status = '' OR (@status = 'inactive' AND NOT i.is_active) OR (@status <> 'inactive' AND i.is_active AND
                        (@status = 'active' OR (@status = 'low' AND {StockStatusSql} = 'Low stock') OR (@status = 'out' AND {StockStatusSql} = 'Out of stock')
                         OR (@status = 'asset' AND i.is_asset))))";
            return PageAsync(sql, new { q = Like(q.Q), cat = q.CategoryId, status = (q.Status ?? "").ToLowerInvariant() }, "is_active DESC, name", q.Page, q.Size);
        }

        /// <summary>Short list for drop-downs: active items with total stock.</summary>
        public async Task<IEnumerable<dynamic>> ItemPickListAsync()
        {
            await using var c = Conn();
            return await c.QueryAsync(@"
                SELECT i.id, i.item_code, i.name, i.unit, i.is_asset, i.avg_cost, i.min_stock, coalesce(s.qty,0) AS available
                FROM public.inv_items i
                LEFT JOIN (SELECT item_id, sum(qty) qty FROM public.inv_stock GROUP BY item_id) s ON s.item_id = i.id
                WHERE i.is_active ORDER BY i.name");
        }

        public async Task<dynamic?> ItemAsync(int id)
        {
            await using var c = Conn();
            var item = await c.QueryFirstOrDefaultAsync(@"
                SELECT i.*, coalesce(c.name,'') AS category, coalesce((SELECT sum(qty) FROM public.inv_stock WHERE item_id = i.id),0) AS available
                FROM public.inv_items i LEFT JOIN public.inv_categories c ON c.id = i.category_id WHERE i.id = @id", new { id });
            if (item == null) return null;
            var byLocation = await c.QueryAsync(@"
                SELECT l.id, l.name, coalesce(s.qty,0) AS qty FROM public.inv_locations l
                LEFT JOIN public.inv_stock s ON s.location_id = l.id AND s.item_id = @id
                WHERE l.is_active OR coalesce(s.qty,0) > 0 ORDER BY l.is_default DESC, l.name", new { id });
            var recent = await c.QueryAsync(@"
                SELECT t.txn_date, t.txn_type, t.qty, t.ref_no, t.party, l.name AS location, t.created_by
                FROM public.inv_transactions t JOIN public.inv_locations l ON l.id = t.location_id
                WHERE t.item_id = @id ORDER BY t.txn_date DESC, t.id DESC LIMIT 15", new { id });
            return new { item, byLocation, recent };
        }

        /// <summary>Stock of one item at each location (for the issue / transfer / damage forms).</summary>
        public async Task<object> AvailabilityAsync(int itemId)
        {
            await using var c = Conn();
            var rows = (await c.QueryAsync<(int id, string name, decimal qty)>(@"
                SELECT l.id, l.name, coalesce(s.qty,0) FROM public.inv_locations l
                LEFT JOIN public.inv_stock s ON s.location_id = l.id AND s.item_id = @itemId
                WHERE l.is_active ORDER BY l.is_default DESC, l.name", new { itemId })).ToList();
            var item = await c.QueryFirstOrDefaultAsync<(string unit, bool isAsset, decimal minStock)>(
                "SELECT unit, is_asset, min_stock FROM public.inv_items WHERE id = @itemId", new { itemId });
            return new
            {
                unit = item.unit,
                isAsset = item.isAsset,
                minStock = item.minStock,
                total = rows.Sum(r => r.qty),
                locations = rows.Select(r => new { r.id, r.name, r.qty })
            };
        }

        public async Task<int> SaveItemAsync(int? id, InvItemDto d, string? imagePath, string by)
        {
            string name = Clean(d.Name, 200, "the item name", true);
            string unit = Clean(d.Unit, 30, "the unit", true);
            string desc = Clean(d.Description, 1000, "description");
            string code = Clean(d.ItemCode, 50, "item code").ToUpperInvariant();
            decimal min = Qty(d.MinStock ?? 0, "minimum stock (alert quantity)", true);
            decimal reorder = Qty(d.ReorderQty ?? 0, "reorder quantity", true);

            return await InTxAsync(async (c, tx) =>
            {
                if (d.CategoryId is > 0)
                    Need(await c.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM public.inv_categories WHERE id=@id)", new { id = d.CategoryId }, tx), "Please choose a category.");

                if (id is > 0)
                {
                    var old = await c.QueryFirstOrDefaultAsync<(string? image, bool isAsset)>(
                        "SELECT image_path, is_asset FROM public.inv_items WHERE id=@id FOR UPDATE", new { id }, tx);
                    Need(old != default, "Item not found.");
                    if (old.isAsset && !d.IsAsset)
                        Need(!await c.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM public.inv_assets WHERE item_id=@id)", new { id }, tx),
                            "This item has assets registered, so it must stay an asset item.");
                    if (d.IsActive == false)
                        Need(await TotalStockAsync(c, tx, id.Value) == 0, "This item still has stock. Issue, transfer or adjust it to 0 before making it inactive.");
                    string? img = imagePath ?? (d.RemoveImage ? null : old.image);
                    if (code.Length == 0) code = await c.ExecuteScalarAsync<string>("SELECT item_code FROM public.inv_items WHERE id=@id", new { id }, tx) ?? "";
                    await c.ExecuteAsync(@"UPDATE public.inv_items SET item_code=@code, name=@name, category_id=@cat, unit=@unit, description=@desc,
                            image_path=@img, is_asset=@asset, min_stock=@min, reorder_qty=@reorder, is_active=coalesce(@active,is_active),
                            updated_at=(now() AT TIME ZONE 'Asia/Kolkata'), updated_by=@by WHERE id=@id",
                        new { code, name, cat = d.CategoryId is > 0 ? d.CategoryId : null, unit, desc, img, asset = d.IsAsset, min, reorder, active = d.IsActive, by, id }, tx);
                    return id.Value;
                }

                decimal opening = Qty(d.OpeningStock ?? 0, "opening stock", true);
                decimal rate = Qty(d.OpeningRate ?? 0, "rate", true);
                if (code.Length == 0)
                {
                    int next = await c.ExecuteScalarAsync<int>("SELECT coalesce(max(id),0) + 1 FROM public.inv_items", null, tx);
                    do { code = "ITM-" + next.ToString("00000"); next++; }
                    while (await c.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM public.inv_items WHERE lower(item_code)=lower(@code))", new { code }, tx));
                }
                int newId = await c.ExecuteScalarAsync<int>(@"INSERT INTO public.inv_items
                        (item_code, name, category_id, unit, description, image_path, is_asset, opening_stock, min_stock, reorder_qty, avg_cost, created_by)
                        VALUES (@code, @name, @cat, @unit, @desc, @img, @asset, @opening, @min, @reorder, @rate, @by) RETURNING id",
                    new { code, name, cat = d.CategoryId is > 0 ? d.CategoryId : null, unit, desc, img = imagePath, asset = d.IsAsset, opening, min, reorder, rate, by }, tx);
                if (opening > 0)
                {
                    int loc = d.OpeningLocationId is > 0 ? d.OpeningLocationId.Value : await DefaultLocationAsync(c, tx);
                    await CheckLocationAsync(c, tx, loc);
                    var item = await LockItemAsync(c, tx, newId);
                    await MoveAsync(c, tx, item, loc, opening, "OPENING", TodayIst, "ITEM", newId, code, null, "Opening stock", by, rate);
                }
                return newId;
            });
        }

        public async Task SaveAlertAsync(int id, InvAlertDto d, string by)
        {
            decimal min = Qty(d.MinStock ?? 0, "alert quantity", true);
            decimal reorder = Qty(d.ReorderQty ?? 0, "reorder quantity", true);
            await using var c = Conn();
            Need(await c.ExecuteAsync(@"UPDATE public.inv_items SET min_stock=@min, reorder_qty=@reorder,
                    updated_at=(now() AT TIME ZONE 'Asia/Kolkata'), updated_by=@by WHERE id=@id", new { min, reorder, by, id }) == 1, "Item not found.");
        }

        // ==================================================================
        // Purchase and inward
        // ==================================================================
        public Task<Page<dynamic>> PurchasesAsync(InvListQuery q) => PageAsync(@"
            SELECT p.id, 'PUR-' || lpad(p.id::text,5,'0') AS no, p.purchase_date, p.item_id, i.item_code, i.name AS item, i.unit,
                   p.vendor_id, coalesce(v.name,'') AS vendor, p.qty, p.unit_price, p.total_amount, p.received_qty,
                   p.qty - p.received_qty AS pending_qty, p.bill_no, p.bill_path, p.remarks, p.created_by, p.created_at,
                   CASE WHEN p.received_qty >= p.qty THEN 'Received' WHEN p.received_qty > 0 THEN 'Part received' ELSE 'Not received' END AS status
            FROM public.inv_purchases p JOIN public.inv_items i ON i.id = p.item_id LEFT JOIN public.inv_vendors v ON v.id = p.vendor_id
            WHERE (@q = '' OR i.name ILIKE '%'||@q||'%' OR i.item_code ILIKE '%'||@q||'%' OR coalesce(v.name,'') ILIKE '%'||@q||'%'
                   OR coalesce(p.bill_no,'') ILIKE '%'||@q||'%' OR 'PUR-' || lpad(p.id::text,5,'0') ILIKE '%'||@q||'%')
              AND (@from::date IS NULL OR p.purchase_date >= @from::date) AND (@to::date IS NULL OR p.purchase_date <= @to::date)
              AND (@status = '' OR (@status = 'pending' AND p.received_qty < p.qty) OR (@status = 'received' AND p.received_qty >= p.qty))",
            new { q = Like(q.Q), from = q.From, to = q.To, status = (q.Status ?? "").ToLowerInvariant() }, "purchase_date DESC, id DESC", q.Page, q.Size);

        public async Task<int> AddPurchaseAsync(InvPurchaseDto d, string? billPath, string by)
        {
            Need(d.ItemId is > 0, "Please choose the item.");
            decimal qty = Qty(d.Qty);
            decimal price = Qty(d.UnitPrice ?? 0, "price", true);
            DateTime date = Day(d.PurchaseDate, "purchase date");
            string billNo = Clean(d.BillNo, 60, "bill number");
            string remarks = Clean(d.Remarks, 500, "remarks");

            return await InTxAsync(async (c, tx) =>
            {
                var item = await LockItemAsync(c, tx, d.ItemId!.Value);
                Need(item.IsActive, "This item is inactive.");
                if (d.VendorId is > 0)
                    Need(await c.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM public.inv_vendors WHERE id=@id)", new { id = d.VendorId }, tx), "Please choose the vendor.");
                int pid = await c.ExecuteScalarAsync<int>(@"INSERT INTO public.inv_purchases
                        (item_id, vendor_id, qty, unit_price, total_amount, purchase_date, bill_no, bill_path, remarks, created_by)
                        VALUES (@item, @vendor, @qty, @price, round(@qty * @price, 2), @date::date, @billNo, @billPath, @remarks, @by) RETURNING id",
                    new { item = item.Id, vendor = d.VendorId is > 0 ? d.VendorId : null, qty, price, date, billNo, billPath, remarks, by }, tx);
                if (d.ReceiveNow)
                {
                    await InwardCoreAsync(c, tx, item, pid, d.VendorId is > 0 ? d.VendorId : null, d.LocationId, qty, price, date,
                        Clean(d.ReceivedBy, 150, "received by") is { Length: > 0 } rb ? rb : by, billNo, "Received with purchase " + No("PUR", pid), by);
                }
                return pid;
            });
        }

        public Task<Page<dynamic>> InwardsAsync(InvListQuery q) => PageAsync(@"
            SELECT w.id, 'INW-' || lpad(w.id::text,5,'0') AS no, w.inward_date, w.item_id, i.item_code, i.name AS item, i.unit,
                   coalesce(v.name,'') AS vendor, l.name AS location, w.qty, w.unit_price, w.received_by, w.challan_no, w.remarks,
                   CASE WHEN w.purchase_id IS NULL THEN '' ELSE 'PUR-' || lpad(w.purchase_id::text,5,'0') END AS purchase_no,
                   w.created_by, w.created_at
            FROM public.inv_inwards w JOIN public.inv_items i ON i.id = w.item_id JOIN public.inv_locations l ON l.id = w.location_id
            LEFT JOIN public.inv_vendors v ON v.id = w.vendor_id
            WHERE (@q = '' OR i.name ILIKE '%'||@q||'%' OR i.item_code ILIKE '%'||@q||'%' OR coalesce(v.name,'') ILIKE '%'||@q||'%'
                   OR w.received_by ILIKE '%'||@q||'%' OR coalesce(w.challan_no,'') ILIKE '%'||@q||'%')
              AND (@from::date IS NULL OR w.inward_date >= @from::date) AND (@to::date IS NULL OR w.inward_date <= @to::date)",
            new { q = Like(q.Q), from = q.From, to = q.To }, "inward_date DESC, id DESC", q.Page, q.Size);

        /// <summary>Purchases not fully received yet (to receive them on the Inward page).</summary>
        public async Task<IEnumerable<dynamic>> PendingPurchasesAsync()
        {
            await using var c = Conn();
            return await c.QueryAsync(@"
                SELECT p.id, 'PUR-' || lpad(p.id::text,5,'0') AS no, p.purchase_date, p.item_id, i.name AS item, i.unit,
                       p.vendor_id, coalesce(v.name,'') AS vendor, p.qty, p.received_qty, p.qty - p.received_qty AS pending_qty, p.unit_price
                FROM public.inv_purchases p JOIN public.inv_items i ON i.id = p.item_id LEFT JOIN public.inv_vendors v ON v.id = p.vendor_id
                WHERE p.received_qty < p.qty ORDER BY p.purchase_date, p.id");
        }

        public async Task<int> AddInwardAsync(InvInwardDto d, string by)
        {
            decimal qty = Qty(d.Qty);
            DateTime date = Day(d.InwardDate, "inward date");
            string receivedBy = Clean(d.ReceivedBy, 150, "who received it", true);
            string challan = Clean(d.ChallanNo, 60, "challan number");
            string remarks = Clean(d.Remarks, 500, "remarks");

            return await InTxAsync(async (c, tx) =>
            {
                int itemId; int? vendorId = d.VendorId is > 0 ? d.VendorId : null; decimal price;
                if (d.PurchaseId is > 0)
                {
                    var p = await c.QueryFirstOrDefaultAsync<(int itemId, int? vendorId, decimal qty, decimal received, decimal price)>(
                        "SELECT item_id, vendor_id, qty, received_qty, unit_price FROM public.inv_purchases WHERE id=@id FOR UPDATE", new { id = d.PurchaseId }, tx);
                    Need(p != default, "Purchase not found.");
                    Need(qty <= p.qty - p.received, $"Only {Fmt(p.qty - p.received)} is still to be received against this purchase.");
                    itemId = p.itemId; vendorId = p.vendorId; price = p.price;
                }
                else
                {
                    Need(d.ItemId is > 0, "Please choose the item.");
                    itemId = d.ItemId!.Value;
                    price = Qty(d.UnitPrice ?? 0, "rate", true);
                }
                var item = await LockItemAsync(c, tx, itemId);
                Need(item.IsActive, "This item is inactive.");
                return await InwardCoreAsync(c, tx, item, d.PurchaseId is > 0 ? d.PurchaseId : null, vendorId, d.LocationId, qty, price, date, receivedBy, challan, remarks, by);
            });
        }

        private static async Task<int> InwardCoreAsync(IDbConnection c, IDbTransaction tx, ItemLock item, int? purchaseId, int? vendorId, int? locationId,
            decimal qty, decimal price, DateTime date, string receivedBy, string challan, string remarks, string by)
        {
            int loc = locationId is > 0 ? locationId.Value : await DefaultLocationAsync(c, tx);
            await CheckLocationAsync(c, tx, loc);
            int id = await c.ExecuteScalarAsync<int>(@"INSERT INTO public.inv_inwards
                    (purchase_id, item_id, vendor_id, location_id, qty, unit_price, inward_date, received_by, challan_no, remarks, created_by)
                    VALUES (@purchaseId, @item, @vendorId, @loc, @qty, @price, @date::date, @receivedBy, @challan, @remarks, @by) RETURNING id",
                new { purchaseId, item = item.Id, vendorId, loc, qty, price, date, receivedBy, challan, remarks, by }, tx);
            if (purchaseId != null)
                await c.ExecuteAsync("UPDATE public.inv_purchases SET received_qty = received_qty + @qty WHERE id = @purchaseId", new { qty, purchaseId }, tx);
            string? vendor = vendorId == null ? null : await c.ExecuteScalarAsync<string>("SELECT name FROM public.inv_vendors WHERE id=@vendorId", new { vendorId }, tx);
            await UpdateAvgCostAsync(c, tx, item, qty, price);
            await MoveAsync(c, tx, item, loc, qty, "INWARD", date, "INWARD", id, No("INW", id), vendor, remarks, by, price);
            return id;
        }

        // ==================================================================
        // Issue (outward)
        // ==================================================================
        public Task<Page<dynamic>> IssuesAsync(InvListQuery q) => PageAsync(@"
            SELECT s.id, 'ISS-' || lpad(s.id::text,5,'0') AS no, s.issue_date, s.item_id, i.item_code, i.name AS item, i.unit, i.is_asset,
                   l.name AS location, s.qty, s.issued_to, s.issued_to_phone, s.department, s.purpose, s.returnable, s.expected_return,
                   s.returned_qty, s.damaged_qty, s.lost_qty,
                   CASE WHEN s.returnable THEN s.qty - s.returned_qty - s.damaged_qty - s.lost_qty ELSE 0 END AS pending_qty,
                   CASE WHEN NOT s.returnable THEN 'Consumed'
                        WHEN s.returned_qty + s.damaged_qty + s.lost_qty >= s.qty THEN 'Returned'
                        WHEN s.returned_qty + s.damaged_qty + s.lost_qty > 0 THEN 'Part returned' ELSE 'With person' END AS status,
                   a.asset_tag, a.serial_no, s.photo_path, s.remarks, s.created_by, s.created_at
            FROM public.inv_issues s JOIN public.inv_items i ON i.id = s.item_id JOIN public.inv_locations l ON l.id = s.location_id
            LEFT JOIN public.inv_assets a ON a.id = s.asset_id
            WHERE (@q = '' OR i.name ILIKE '%'||@q||'%' OR i.item_code ILIKE '%'||@q||'%' OR s.issued_to ILIKE '%'||@q||'%'
                   OR coalesce(s.department,'') ILIKE '%'||@q||'%' OR s.purpose ILIKE '%'||@q||'%' OR coalesce(a.serial_no,'') ILIKE '%'||@q||'%'
                   OR 'ISS-' || lpad(s.id::text,5,'0') ILIKE '%'||@q||'%')
              AND (@from::date IS NULL OR s.issue_date >= @from::date) AND (@to::date IS NULL OR s.issue_date <= @to::date)
              AND (@status = '' OR (@status = 'pending' AND s.returnable AND s.returned_qty + s.damaged_qty + s.lost_qty < s.qty)
                   OR (@status = 'returned' AND s.returnable AND s.returned_qty + s.damaged_qty + s.lost_qty >= s.qty)
                   OR (@status = 'consumed' AND NOT s.returnable))",
            new { q = Like(q.Q), from = q.From, to = q.To, status = (q.Status ?? "").ToLowerInvariant() }, "issue_date DESC, id DESC", q.Page, q.Size);

        public async Task<int> AddIssueAsync(InvIssueDto d, string? photo, string by)
        {
            Need(d.ItemId is > 0, "Please choose the item.");
            Need(d.LocationId is > 0, "Please choose the store / location to issue from.");
            decimal qty = Qty(d.Qty);
            string to = Clean(d.IssuedTo, 150, "the name of the person", true);
            string phone = Clean(d.IssuedToPhone, 30, "phone");
            string dept = Clean(d.Department, 150, "department");
            string purpose = Clean(d.Purpose, 300, "the purpose", true);
            DateTime date = Day(d.IssueDate, "issue date");
            DateTime? expected = d.Returnable && d.ExpectedReturn != null ? d.ExpectedReturn.Value.Date : null;
            if (expected != null) Need(expected >= date, "Expected return date cannot be before the issue date.");
            string condition = Clean(d.Condition, 300, "condition");
            string remarks = Clean(d.Remarks, 500, "remarks");

            return await InTxAsync(async (c, tx) =>
            {
                var item = await LockItemAsync(c, tx, d.ItemId!.Value);
                Need(item.IsActive, "This item is inactive.");
                await CheckLocationAsync(c, tx, d.LocationId!.Value);
                int? assetId = null;
                if (item.IsAsset)
                {
                    Need(d.AssetId is > 0, "This is an asset item. Please choose which asset (serial number) you are giving.");
                    Need(qty == 1, "An asset is given one at a time (quantity 1).");
                    Need(d.Returnable, "An asset must be returnable.");
                    var a = await c.QueryFirstOrDefaultAsync<(int itemId, string status)>(
                        "SELECT item_id, status FROM public.inv_assets WHERE id=@id FOR UPDATE", new { id = d.AssetId }, tx);
                    Need(a != default && a.itemId == item.Id, "Asset not found for this item.");
                    Need(a.status == "In Stock", $"This asset is not in stock (status: {a.status}).");
                    assetId = d.AssetId;
                }
                int id = await c.ExecuteScalarAsync<int>(@"INSERT INTO public.inv_issues
                        (item_id, location_id, asset_id, qty, issued_to, issued_to_phone, department, purpose, issue_date, returnable, expected_return,
                         photo_path, remarks, created_by)
                        VALUES (@item, @loc, @assetId, @qty, @to, @phone, @dept, @purpose, @date::date, @ret, @expected::date, @photo, @remarks, @by) RETURNING id",
                    new { item = item.Id, loc = d.LocationId, assetId, qty, to, phone, dept, purpose, date, ret = d.Returnable, expected, photo,
                          remarks = string.Join(" | ", new[] { condition.Length > 0 ? "Condition: " + condition : "", remarks }.Where(x => x.Length > 0)), by }, tx);
                await MoveAsync(c, tx, item, d.LocationId!.Value, -qty, "ISSUE", date, "ISSUE", id, No("ISS", id), to, purpose, by);
                if (assetId != null)
                {
                    await c.ExecuteAsync(@"UPDATE public.inv_assets SET status='Assigned', current_holder=@to, current_issue_id=@id, location_id=@loc,
                            updated_at=(now() AT TIME ZONE 'Asia/Kolkata'), updated_by=@by WHERE id=@assetId", new { to, id, loc = d.LocationId, by, assetId }, tx);
                    await c.ExecuteAsync(@"INSERT INTO public.inv_asset_assignments (asset_id, issue_id, assigned_to, department, assigned_date, condition_out, photo_out, created_by)
                            VALUES (@assetId, @id, @to, @dept, @date::date, @condition, @photo, @by)", new { assetId, id, to, dept, date, condition, photo, by }, tx);
                }
                return id;
            });
        }

        /// <summary>People who received items before (for the "issued to" suggestions), plus admin staff names.</summary>
        public async Task<IEnumerable<dynamic>> PeopleAsync(string? q)
        {
            await using var c = Conn();
            return await c.QueryAsync(@"
                SELECT name, max(phone) AS phone, max(department) AS department FROM (
                    SELECT issued_to AS name, issued_to_phone AS phone, department FROM public.inv_issues
                    UNION ALL
                    SELECT trim(coalesce(""FirstName"",'') || ' ' || coalesce(""LastName"",'')), ""MobileNo"", 'Staff' FROM public.""Admins"" WHERE ""IsActive"" AND NOT ""IsDeleted""
                ) p WHERE name <> '' AND (@q = '' OR name ILIKE '%'||@q||'%')
                GROUP BY name ORDER BY name LIMIT 20", new { q = Like(q) });
        }

        // ==================================================================
        // Return
        // ==================================================================
        public Task<Page<dynamic>> ReturnsAsync(InvListQuery q) => PageAsync(@"
            SELECT r.id, 'RET-' || lpad(r.id::text,5,'0') AS no, r.return_date, 'ISS-' || lpad(s.id::text,5,'0') AS issue_no, s.issue_date,
                   s.issued_to, s.department, i.name AS item, i.unit, a.asset_tag, s.qty AS issued_qty,
                   r.qty_good, r.qty_damaged, r.qty_lost, r.received_by, r.condition, r.photo_path, r.remarks, r.created_by, r.created_at,
                   s.qty - s.returned_qty - s.damaged_qty - s.lost_qty AS still_pending
            FROM public.inv_returns r JOIN public.inv_issues s ON s.id = r.issue_id JOIN public.inv_items i ON i.id = s.item_id
            LEFT JOIN public.inv_assets a ON a.id = s.asset_id
            WHERE (@q = '' OR i.name ILIKE '%'||@q||'%' OR s.issued_to ILIKE '%'||@q||'%' OR r.received_by ILIKE '%'||@q||'%'
                   OR 'ISS-' || lpad(s.id::text,5,'0') ILIKE '%'||@q||'%')
              AND (@from::date IS NULL OR r.return_date >= @from::date) AND (@to::date IS NULL OR r.return_date <= @to::date)",
            new { q = Like(q.Q), from = q.From, to = q.To }, "return_date DESC, id DESC", q.Page, q.Size);

        public async Task<int> AddReturnAsync(InvReturnDto d, string? photo, string by)
        {
            Need(d.IssueId is > 0, "Please choose the issue entry being returned.");
            decimal good = Qty(d.QtyGood ?? 0, "good quantity", true);
            decimal damaged = Qty(d.QtyDamaged ?? 0, "damaged quantity", true);
            decimal lost = Qty(d.QtyLost ?? 0, "lost quantity", true);
            Need(good + damaged + lost > 0, "Please enter how many came back (good, damaged or lost).");
            DateTime date = Day(d.ReturnDate, "return date");
            string receivedBy = Clean(d.ReceivedBy, 150, "who received it", true);
            string condition = Clean(d.Condition, 300, "condition");
            string remarks = Clean(d.Remarks, 500, "remarks");

            return await InTxAsync(async (c, tx) =>
            {
                var s = await c.QueryFirstOrDefaultAsync<IssueRow>(
                    @"SELECT item_id AS ItemId, location_id AS LocationId, asset_id AS AssetId, qty AS Qty, returned_qty AS Returned,
                             damaged_qty AS Damaged, lost_qty AS Lost, returnable AS Returnable, issue_date::timestamp AS IssueDate, issued_to AS IssuedTo
                      FROM public.inv_issues WHERE id=@id FOR UPDATE", new { id = d.IssueId }, tx);
                Need(s != null, "Issue entry not found.");
                Need(s.Returnable, "This item was given as consumable (not returnable).");
                decimal pending = s.Qty - s.Returned - s.Damaged - s.Lost;
                Need(pending > 0, "Everything from this issue is already returned.");
                Need(good + damaged + lost <= pending, $"Only {Fmt(pending)} is pending with {s.IssuedTo}. You entered {Fmt(good + damaged + lost)}.");
                Need(date >= s.IssueDate.Date, "Return date cannot be before the issue date.");

                var item = await LockItemAsync(c, tx, s.ItemId);
                int id = await c.ExecuteScalarAsync<int>(@"INSERT INTO public.inv_returns
                        (issue_id, qty_good, qty_damaged, qty_lost, return_date, received_by, condition, photo_path, remarks, created_by)
                        VALUES (@issue, @good, @damaged, @lost, @date::date, @receivedBy, @condition, @photo, @remarks, @by) RETURNING id",
                    new { issue = d.IssueId, good, damaged, lost, date, receivedBy, condition, photo, remarks, by }, tx);
                await c.ExecuteAsync(@"UPDATE public.inv_issues SET returned_qty = returned_qty + @good, damaged_qty = damaged_qty + @damaged,
                        lost_qty = lost_qty + @lost WHERE id = @issue", new { good, damaged, lost, issue = d.IssueId }, tx);

                string retNo = No("RET", id);
                if (good > 0)
                    await MoveAsync(c, tx, item, s.LocationId, good, "RETURN", date, "RETURN", id, retNo, s.IssuedTo, condition, by);
                foreach (var (kind, q2) in new[] { ("Damaged", damaged), ("Lost", lost) })
                {
                    if (q2 <= 0) continue;
                    // Not put back in stock: kept as a damaged / lost record against the person.
                    await c.ExecuteAsync(@"INSERT INTO public.inv_damages (item_id, location_id, kind, qty, source, issue_id, asset_id, person, report_date, photo_path, remarks, created_by)
                            VALUES (@item, @loc, @kind, @q2, 'Return', @issue, @asset, @person, @date::date, @photo, @remarks, @by)",
                        new { item = item.Id, loc = s.LocationId, kind, q2, issue = d.IssueId, asset = s.AssetId, person = s.IssuedTo, date, photo,
                              remarks = $"From return {retNo}" + (condition.Length > 0 ? ": " + condition : ""), by }, tx);
                }

                if (s.AssetId != null)
                {
                    string status = good > 0 ? "In Stock" : damaged > 0 ? "Damaged" : "Lost";
                    await c.ExecuteAsync(@"UPDATE public.inv_assets SET status=@status, current_holder=NULL, current_issue_id=NULL,
                            updated_at=(now() AT TIME ZONE 'Asia/Kolkata'), updated_by=@by WHERE id=@asset", new { status, by, asset = s.AssetId }, tx);
                    await c.ExecuteAsync(@"UPDATE public.inv_asset_assignments SET returned_date=@date::date, condition_in=@cond, photo_in=@photo
                            WHERE issue_id=@issue AND returned_date IS NULL", new { date, cond = (status + (condition.Length > 0 ? ": " + condition : "")), photo, issue = d.IssueId }, tx);
                }
                return id;
            });
        }

        /// <summary>Items still with people (returnable, not fully back).</summary>
        public Task<Page<dynamic>> PendingAsync(InvListQuery q) => PageAsync(@"
            SELECT s.id, 'ISS-' || lpad(s.id::text,5,'0') AS no, s.issue_date, s.issued_to, s.issued_to_phone, s.department, s.purpose,
                   s.item_id, i.item_code, i.name AS item, i.unit, a.asset_tag, a.serial_no, s.qty,
                   s.returned_qty + s.damaged_qty + s.lost_qty AS settled_qty,
                   s.qty - s.returned_qty - s.damaged_qty - s.lost_qty AS pending_qty,
                   ((now() AT TIME ZONE 'Asia/Kolkata')::date - s.issue_date) AS days_pending,
                   s.expected_return,
                   (s.expected_return IS NOT NULL AND s.expected_return < (now() AT TIME ZONE 'Asia/Kolkata')::date) AS overdue,
                   s.photo_path
            FROM public.inv_issues s JOIN public.inv_items i ON i.id = s.item_id LEFT JOIN public.inv_assets a ON a.id = s.asset_id
            WHERE s.returnable AND s.returned_qty + s.damaged_qty + s.lost_qty < s.qty
              AND (@q = '' OR s.issued_to ILIKE '%'||@q||'%' OR i.name ILIKE '%'||@q||'%' OR coalesce(s.department,'') ILIKE '%'||@q||'%'
                   OR coalesce(a.serial_no,'') ILIKE '%'||@q||'%' OR 'ISS-' || lpad(s.id::text,5,'0') ILIKE '%'||@q||'%')
              AND (@status = '' OR (@status = 'overdue' AND s.expected_return < (now() AT TIME ZONE 'Asia/Kolkata')::date))
              AND (@from::date IS NULL OR s.issue_date >= @from::date) AND (@to::date IS NULL OR s.issue_date <= @to::date)",
            new { q = Like(q.Q), from = q.From, to = q.To, status = (q.Status ?? "").ToLowerInvariant() }, "issue_date, id", q.Page, q.Size);

        public async Task<IEnumerable<dynamic>> PendingByPersonAsync(string? q)
        {
            await using var c = Conn();
            return await c.QueryAsync(@"
                SELECT min(s.issued_to) AS person, max(s.department) AS department, max(s.issued_to_phone) AS phone,
                       count(*)::int AS entries, sum(s.qty - s.returned_qty - s.damaged_qty - s.lost_qty) AS pending_qty,
                       min(s.issue_date) AS oldest_issue,
                       ((now() AT TIME ZONE 'Asia/Kolkata')::date - min(s.issue_date)) AS oldest_days,
                       string_agg(DISTINCT i.name, ', ') AS items,
                       bool_or(s.expected_return IS NOT NULL AND s.expected_return < (now() AT TIME ZONE 'Asia/Kolkata')::date) AS overdue
                FROM public.inv_issues s JOIN public.inv_items i ON i.id = s.item_id
                WHERE s.returnable AND s.returned_qty + s.damaged_qty + s.lost_qty < s.qty
                  AND (@q = '' OR s.issued_to ILIKE '%'||@q||'%' OR i.name ILIKE '%'||@q||'%')
                GROUP BY lower(trim(s.issued_to)) ORDER BY min(s.issue_date)", new { q = Like(q) });
        }

        // ==================================================================
        // Damaged / missing / lost
        // ==================================================================
        public Task<Page<dynamic>> DamagesAsync(InvListQuery q) => PageAsync(@"
            SELECT d.id, 'DMG-' || lpad(d.id::text,5,'0') AS no, d.report_date, d.kind, d.qty, d.source, d.person,
                   i.item_code, i.name AS item, i.unit, l.name AS location, a.asset_tag, a.serial_no,
                   round(d.qty * i.avg_cost, 2) AS value, d.photo_path, d.remarks, d.created_by, d.created_at,
                   CASE WHEN d.issue_id IS NULL THEN '' ELSE 'ISS-' || lpad(d.issue_id::text,5,'0') END AS issue_no
            FROM public.inv_damages d JOIN public.inv_items i ON i.id = d.item_id JOIN public.inv_locations l ON l.id = d.location_id
            LEFT JOIN public.inv_assets a ON a.id = d.asset_id
            WHERE (@q = '' OR i.name ILIKE '%'||@q||'%' OR coalesce(d.person,'') ILIKE '%'||@q||'%' OR coalesce(d.remarks,'') ILIKE '%'||@q||'%')
              AND (@status = '' OR lower(d.kind) = @status)
              AND (@from::date IS NULL OR d.report_date >= @from::date) AND (@to::date IS NULL OR d.report_date <= @to::date)",
            new { q = Like(q.Q), from = q.From, to = q.To, status = (q.Status ?? "").ToLowerInvariant() }, "report_date DESC, id DESC", q.Page, q.Size);

        public async Task<int> AddDamageAsync(InvDamageDto d, string? photo, string by)
        {
            Need(d.ItemId is > 0, "Please choose the item.");
            Need(d.LocationId is > 0, "Please choose the store / location.");
            string kind = d.Kind is "Damaged" or "Missing" or "Lost" ? d.Kind : throw new InvError("Please choose Damaged, Missing or Lost.");
            decimal qty = Qty(d.Qty);
            DateTime date = Day(d.ReportDate, "date");
            string remarks = Clean(d.Remarks, 500, "remarks", true);
            return await InTxAsync(async (c, tx) =>
            {
                var item = await LockItemAsync(c, tx, d.ItemId!.Value);
                Need(!item.IsAsset, "For an asset (laptop, tablet …) use Asset Tracking → Mark damaged / lost, so the right serial number is marked.");
                await CheckLocationAsync(c, tx, d.LocationId!.Value);
                int id = await c.ExecuteScalarAsync<int>(@"INSERT INTO public.inv_damages (item_id, location_id, kind, qty, source, report_date, photo_path, remarks, created_by)
                        VALUES (@item, @loc, @kind, @qty, 'Stock', @date::date, @photo, @remarks, @by) RETURNING id",
                    new { item = item.Id, loc = d.LocationId, kind, qty, date, photo, remarks, by }, tx);
                await MoveAsync(c, tx, item, d.LocationId!.Value, -qty, kind.ToUpperInvariant(), date, "DAMAGE", id, No("DMG", id), null, remarks, by);
                return id;
            });
        }

        // ==================================================================
        // Assets
        // ==================================================================
        public Task<Page<dynamic>> AssetsAsync(InvListQuery q) => PageAsync(@"
            SELECT a.id, a.asset_tag, a.item_id, i.name AS item, i.item_code, a.serial_no, a.brand, a.model, a.purchase_date, a.purchase_price,
                   a.warranty_till, a.status, a.current_holder, a.location_id, coalesce(l.name,'') AS location, a.remarks,
                   (SELECT count(*) FROM public.inv_asset_assignments x WHERE x.asset_id = a.id)::int AS times_assigned,
                   CASE WHEN a.current_issue_id IS NULL THEN '' ELSE 'ISS-' || lpad(a.current_issue_id::text,5,'0') END AS issue_no,
                   (SELECT x.assigned_date FROM public.inv_asset_assignments x WHERE x.asset_id = a.id AND x.returned_date IS NULL ORDER BY x.id DESC LIMIT 1) AS assigned_since
            FROM public.inv_assets a JOIN public.inv_items i ON i.id = a.item_id LEFT JOIN public.inv_locations l ON l.id = a.location_id
            WHERE (@q = '' OR a.asset_tag ILIKE '%'||@q||'%' OR coalesce(a.serial_no,'') ILIKE '%'||@q||'%' OR i.name ILIKE '%'||@q||'%'
                   OR coalesce(a.brand,'') ILIKE '%'||@q||'%' OR coalesce(a.model,'') ILIKE '%'||@q||'%' OR coalesce(a.current_holder,'') ILIKE '%'||@q||'%')
              AND (@status = '' OR lower(a.status) = @status) AND (@item IS NULL OR a.item_id = @item)",
            new { q = Like(q.Q), status = (q.Status ?? "").ToLowerInvariant(), item = q.ItemId }, "asset_tag", q.Page, q.Size);

        public async Task<IEnumerable<dynamic>> AssetsInStockAsync(int itemId)
        {
            await using var c = Conn();
            return await c.QueryAsync(@"SELECT a.id, a.asset_tag, a.serial_no, a.brand, a.model, a.location_id, coalesce(l.name,'') AS location
                FROM public.inv_assets a LEFT JOIN public.inv_locations l ON l.id = a.location_id
                WHERE a.item_id = @itemId AND a.status = 'In Stock' ORDER BY a.asset_tag", new { itemId });
        }

        public async Task<IEnumerable<dynamic>> AssetHistoryAsync(int assetId)
        {
            await using var c = Conn();
            return await c.QueryAsync(@"SELECT x.*, CASE WHEN x.issue_id IS NULL THEN '' ELSE 'ISS-' || lpad(x.issue_id::text,5,'0') END AS issue_no,
                       (coalesce(x.returned_date, (now() AT TIME ZONE 'Asia/Kolkata')::date) - x.assigned_date) AS days
                FROM public.inv_asset_assignments x WHERE x.asset_id = @assetId ORDER BY x.assigned_date DESC, x.id DESC", new { assetId });
        }

        public async Task<int> SaveAssetAsync(int? id, InvAssetDto d, string by)
        {
            string serial = Clean(d.SerialNo, 100, "serial number");
            string tag = Clean(d.AssetTag, 50, "asset tag").ToUpperInvariant();
            var v = new
            {
                serial,
                brand = Clean(d.Brand, 100, "brand"),
                model = Clean(d.Model, 100, "model"),
                pdate = d.PurchaseDate?.Date,
                price = d.PurchasePrice is null ? (decimal?)null : Qty(d.PurchasePrice, "price", true),
                warranty = d.WarrantyTill?.Date,
                remarks = Clean(d.Remarks, 500, "remarks"),
                by
            };
            if (v.pdate != null) Day(v.pdate, "purchase date");
            return await InTxAsync(async (c, tx) =>
            {
                if (id is > 0)
                {
                    if (tag.Length == 0) tag = await c.ExecuteScalarAsync<string>("SELECT asset_tag FROM public.inv_assets WHERE id=@id", new { id }, tx) ?? "";
                    Need(await c.ExecuteAsync(@"UPDATE public.inv_assets SET asset_tag=@tag, serial_no=@serial, brand=@brand, model=@model, purchase_date=@pdate::date,
                            purchase_price=@price, warranty_till=@warranty::date, remarks=@remarks, updated_at=(now() AT TIME ZONE 'Asia/Kolkata'), updated_by=@by
                            WHERE id=@id", new { v.serial, v.brand, v.model, v.pdate, v.price, v.warranty, v.remarks, v.by, tag, id }, tx) == 1, "Asset not found.");
                    return id.Value;
                }
                Need(d.ItemId is > 0, "Please choose the item (only items marked as asset are shown).");
                var item = await LockItemAsync(c, tx, d.ItemId!.Value);
                Need(item.IsAsset, "This item is not marked as an asset. Edit the item and tick \"Track as asset\" first.");
                int loc = d.LocationId is > 0 ? d.LocationId.Value : await DefaultLocationAsync(c, tx);
                await CheckLocationAsync(c, tx, loc);
                if (!d.AddToStock)
                {
                    decimal stock = await StockAtAsync(c, tx, item.Id, loc);
                    int registered = await c.ExecuteScalarAsync<int>("SELECT count(*) FROM public.inv_assets WHERE item_id=@i AND location_id=@loc AND status='In Stock'", new { i = item.Id, loc }, tx);
                    Need(registered < stock, $"Stock of \"{item.Name}\" at this location is {Fmt(stock)} and {registered} asset(s) are already registered. " +
                                             "Do the purchase / inward first, or tick \"Add 1 to stock now\".");
                }
                if (tag.Length == 0)
                {
                    int next = await c.ExecuteScalarAsync<int>("SELECT coalesce(max(id),0) + 1 FROM public.inv_assets", null, tx);
                    do { tag = "AST-" + next.ToString("00000"); next++; }
                    while (await c.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM public.inv_assets WHERE lower(asset_tag)=lower(@tag))", new { tag }, tx));
                }
                int newId = await c.ExecuteScalarAsync<int>(@"INSERT INTO public.inv_assets
                        (asset_tag, item_id, serial_no, brand, model, purchase_date, purchase_price, warranty_till, location_id, remarks, created_by)
                        VALUES (@tag, @item, @serial, @brand, @model, @pdate::date, @price, @warranty::date, @loc, @remarks, @by) RETURNING id",
                    new { tag, item = item.Id, v.serial, v.brand, v.model, v.pdate, v.price, v.warranty, loc, v.remarks, v.by }, tx);
                if (d.AddToStock)
                {
                    if (v.price is > 0) await UpdateAvgCostAsync(c, tx, item, 1, v.price.Value);
                    await MoveAsync(c, tx, item, loc, 1, "ADJUST_IN", v.pdate ?? TodayIst, "ASSET", newId, tag, null, "Asset registered " + tag, by, v.price ?? 0);
                }
                return newId;
            });
        }

        public async Task SetAssetStatusAsync(int id, InvAssetStatusDto d, string by)
        {
            string status = d.Status ?? "";
            Need(status is "Damaged" or "Lost" or "Repaired", "Unknown status.");
            DateTime date = Day(d.Date ?? TodayIst);
            string remarks = Clean(d.Remarks, 500, "remarks", true);
            await InTxAsync(async (c, tx) =>
            {
                var a = await c.QueryFirstOrDefaultAsync<(int itemId, string status, int? loc, string tag)>(
                    "SELECT item_id, status, location_id, asset_tag FROM public.inv_assets WHERE id=@id FOR UPDATE", new { id }, tx);
                Need(a != default, "Asset not found.");
                var item = await LockItemAsync(c, tx, a.itemId);
                int loc = a.loc ?? await DefaultLocationAsync(c, tx);
                if (status == "Repaired")
                {
                    Need(a.status == "Damaged", "Only a damaged asset can be marked repaired.");
                    await MoveAsync(c, tx, item, loc, 1, "ADJUST_IN", date, "ASSET", id, a.tag, null, "Repaired: " + remarks, by);
                    await c.ExecuteAsync("UPDATE public.inv_assets SET status='In Stock', updated_at=(now() AT TIME ZONE 'Asia/Kolkata'), updated_by=@by WHERE id=@id", new { by, id }, tx);
                    return 0;
                }
                Need(a.status == "In Stock", a.status == "Assigned"
                    ? "This asset is with a person. Record it on Stock Return (damaged / lost) instead."
                    : $"This asset is already {a.status}.");
                int dmg = await c.ExecuteScalarAsync<int>(@"INSERT INTO public.inv_damages (item_id, location_id, kind, qty, source, asset_id, report_date, remarks, created_by)
                        VALUES (@item, @loc, @status, 1, 'Stock', @id, @date::date, @remarks, @by) RETURNING id",
                    new { item = item.Id, loc, status, id, date, remarks, by }, tx);
                await MoveAsync(c, tx, item, loc, -1, status.ToUpperInvariant(), date, "DAMAGE", dmg, No("DMG", dmg), null, a.tag + ": " + remarks, by);
                await c.ExecuteAsync("UPDATE public.inv_assets SET status=@status, updated_at=(now() AT TIME ZONE 'Asia/Kolkata'), updated_by=@by WHERE id=@id", new { status, by, id }, tx);
                return 0;
            });
        }

        // ==================================================================
        // Transfer and adjustment
        // ==================================================================
        public Task<Page<dynamic>> TransfersAsync(InvListQuery q) => PageAsync(@"
            SELECT t.id, 'TRF-' || lpad(t.id::text,5,'0') AS no, t.transfer_date, i.item_code, i.name AS item, i.unit,
                   f.name AS from_location, o.name AS to_location, t.qty, t.remarks, t.created_by, t.created_at
            FROM public.inv_transfers t JOIN public.inv_items i ON i.id = t.item_id
            JOIN public.inv_locations f ON f.id = t.from_location_id JOIN public.inv_locations o ON o.id = t.to_location_id
            WHERE (@q = '' OR i.name ILIKE '%'||@q||'%' OR f.name ILIKE '%'||@q||'%' OR o.name ILIKE '%'||@q||'%')
              AND (@from::date IS NULL OR t.transfer_date >= @from::date) AND (@to::date IS NULL OR t.transfer_date <= @to::date)",
            new { q = Like(q.Q), from = q.From, to = q.To }, "transfer_date DESC, id DESC", q.Page, q.Size);

        public async Task<int> AddTransferAsync(InvTransferDto d, string by)
        {
            Need(d.ItemId is > 0, "Please choose the item.");
            Need(d.FromLocationId is > 0 && d.ToLocationId is > 0, "Please choose both places (from and to).");
            Need(d.FromLocationId != d.ToLocationId, "From and To cannot be the same place.");
            decimal qty = Qty(d.Qty);
            DateTime date = Day(d.TransferDate, "transfer date");
            string remarks = Clean(d.Remarks, 500, "remarks");
            return await InTxAsync(async (c, tx) =>
            {
                var item = await LockItemAsync(c, tx, d.ItemId!.Value);
                await CheckLocationAsync(c, tx, d.FromLocationId!.Value);
                await CheckLocationAsync(c, tx, d.ToLocationId!.Value);
                int id = await c.ExecuteScalarAsync<int>(@"INSERT INTO public.inv_transfers (item_id, from_location_id, to_location_id, qty, transfer_date, remarks, created_by)
                        VALUES (@item, @f, @t, @qty, @date::date, @remarks, @by) RETURNING id",
                    new { item = item.Id, f = d.FromLocationId, t = d.ToLocationId, qty, date, remarks, by }, tx);
                string no = No("TRF", id);
                string toName = await c.ExecuteScalarAsync<string>("SELECT name FROM public.inv_locations WHERE id=@id", new { id = d.ToLocationId }, tx) ?? "";
                string fromName = await c.ExecuteScalarAsync<string>("SELECT name FROM public.inv_locations WHERE id=@id", new { id = d.FromLocationId }, tx) ?? "";
                await MoveAsync(c, tx, item, d.FromLocationId!.Value, -qty, "TRANSFER_OUT", date, "TRANSFER", id, no, toName, remarks, by);
                await MoveAsync(c, tx, item, d.ToLocationId!.Value, qty, "TRANSFER_IN", date, "TRANSFER", id, no, fromName, remarks, by);
                if (item.IsAsset)
                {
                    // move that many in-stock assets along (oldest tags first)
                    await c.ExecuteAsync(@"UPDATE public.inv_assets SET location_id=@t WHERE id IN (
                            SELECT id FROM public.inv_assets WHERE item_id=@item AND location_id=@f AND status='In Stock' ORDER BY asset_tag LIMIT @n)",
                        new { t = d.ToLocationId, item = item.Id, f = d.FromLocationId, n = (int)qty }, tx);
                }
                return id;
            });
        }

        public Task<Page<dynamic>> AdjustmentsAsync(InvListQuery q) => PageAsync(@"
            SELECT a.id, 'ADJ-' || lpad(a.id::text,5,'0') AS no, a.adjust_date, i.item_code, i.name AS item, i.unit, l.name AS location,
                   a.system_qty, a.physical_qty, a.difference, a.reason, round(a.difference * i.avg_cost, 2) AS value, a.created_by, a.created_at
            FROM public.inv_adjustments a JOIN public.inv_items i ON i.id = a.item_id JOIN public.inv_locations l ON l.id = a.location_id
            WHERE (@q = '' OR i.name ILIKE '%'||@q||'%' OR a.reason ILIKE '%'||@q||'%')
              AND (@from::date IS NULL OR a.adjust_date >= @from::date) AND (@to::date IS NULL OR a.adjust_date <= @to::date)",
            new { q = Like(q.Q), from = q.From, to = q.To }, "adjust_date DESC, id DESC", q.Page, q.Size);

        public async Task<int> AddAdjustmentAsync(InvAdjustDto d, string by)
        {
            Need(d.ItemId is > 0, "Please choose the item.");
            Need(d.LocationId is > 0, "Please choose the store / location.");
            decimal physical = Qty(d.PhysicalQty, "physical (counted) quantity", true);
            string reason = Clean(d.Reason, 300, "the reason", true);
            DateTime date = Day(d.AdjustDate, "date");
            return await InTxAsync(async (c, tx) =>
            {
                var item = await LockItemAsync(c, tx, d.ItemId!.Value);
                await CheckLocationAsync(c, tx, d.LocationId!.Value);
                decimal system = await StockAtAsync(c, tx, item.Id, d.LocationId!.Value);
                decimal diff = physical - system;
                Need(diff != 0, $"System stock is already {Fmt(system)}. Nothing to adjust.");
                int id = await c.ExecuteScalarAsync<int>(@"INSERT INTO public.inv_adjustments (item_id, location_id, system_qty, physical_qty, difference, reason, adjust_date, created_by)
                        VALUES (@item, @loc, @system, @physical, @diff, @reason, @date::date, @by) RETURNING id",
                    new { item = item.Id, loc = d.LocationId, system, physical, diff, reason, date, by }, tx);
                await MoveAsync(c, tx, item, d.LocationId!.Value, diff, diff > 0 ? "ADJUST_IN" : "ADJUST_OUT", date, "ADJUST", id, No("ADJ", id), null, reason, by);
                return id;
            });
        }

        // ==================================================================
        // Low stock and dashboard
        // ==================================================================
        public Task<Page<dynamic>> LowStockAsync(InvListQuery q) => PageAsync($@"
            SELECT i.id, i.item_code, i.name, i.unit, coalesce(c.name,'') AS category, coalesce(s.qty,0) AS available,
                   i.min_stock, i.reorder_qty, {StockStatusSql} AS stock_status,
                   (SELECT max(t.txn_date) FROM public.inv_transactions t WHERE t.item_id = i.id AND t.qty > 0) AS last_in
            FROM public.inv_items i LEFT JOIN public.inv_categories c ON c.id = i.category_id
            LEFT JOIN (SELECT item_id, sum(qty) qty FROM public.inv_stock GROUP BY item_id) s ON s.item_id = i.id
            WHERE i.is_active AND (@q = '' OR i.name ILIKE '%'||@q||'%' OR i.item_code ILIKE '%'||@q||'%')
              AND ((@status IN ('', 'low') AND i.min_stock > 0 AND coalesce(s.qty,0) > 0 AND coalesce(s.qty,0) <= i.min_stock)
                OR (@status IN ('', 'out') AND coalesce(s.qty,0) <= 0)
                OR (@status = 'all'))",
            new { q = Like(q.Q), status = (q.Status ?? "").ToLowerInvariant() }, "available, name", q.Page, q.Size);

        public async Task<object> DashboardAsync()
        {
            await using var c = Conn();
            var cards = await c.QueryFirstAsync($@"
                WITH st AS (SELECT item_id, sum(qty) qty FROM public.inv_stock GROUP BY item_id)
                SELECT
                  (SELECT count(*) FROM public.inv_items WHERE is_active)::int AS total_items,
                  (SELECT coalesce(sum(qty),0) FROM public.inv_stock) AS total_stock,
                  (SELECT coalesce(sum(round(s.qty * i.avg_cost, 2)),0) FROM st s JOIN public.inv_items i ON i.id = s.item_id) AS stock_value,
                  (SELECT coalesce(sum(qty),0) FROM public.inv_purchases) AS purchased_qty,
                  (SELECT coalesce(sum(total_amount),0) FROM public.inv_purchases) AS purchased_value,
                  (SELECT count(*) FROM public.inv_purchases)::int AS purchase_entries,
                  (SELECT coalesce(sum(qty),0) FROM public.inv_issues) AS issued_qty,
                  (SELECT count(*) FROM public.inv_issues)::int AS issue_entries,
                  (SELECT coalesce(sum(qty - returned_qty - damaged_qty - lost_qty),0) FROM public.inv_issues WHERE returnable) AS pending_qty,
                  (SELECT count(DISTINCT lower(trim(issued_to))) FROM public.inv_issues WHERE returnable AND returned_qty + damaged_qty + lost_qty < qty)::int AS pending_people,
                  (SELECT count(*) FROM public.inv_items i LEFT JOIN st s ON s.item_id = i.id
                    WHERE i.is_active AND i.min_stock > 0 AND coalesce(s.qty,0) > 0 AND coalesce(s.qty,0) <= i.min_stock)::int AS low_items,
                  (SELECT count(*) FROM public.inv_items i LEFT JOIN st s ON s.item_id = i.id WHERE i.is_active AND coalesce(s.qty,0) <= 0)::int AS out_items,
                  (SELECT coalesce(sum(qty),0) FROM public.inv_damages WHERE kind = 'Damaged') AS damaged_qty,
                  (SELECT coalesce(sum(qty),0) FROM public.inv_damages WHERE kind IN ('Lost','Missing')) AS lost_qty,
                  (SELECT count(*) FROM public.inv_assets WHERE status <> 'Retired')::int AS total_assets,
                  (SELECT count(*) FROM public.inv_assets WHERE status = 'Assigned')::int AS assigned_assets");
            var low = await c.QueryAsync($@"
                SELECT i.id, i.name, i.unit, coalesce(s.qty,0) AS available, i.min_stock, i.reorder_qty, {StockStatusSql} AS stock_status
                FROM public.inv_items i LEFT JOIN (SELECT item_id, sum(qty) qty FROM public.inv_stock GROUP BY item_id) s ON s.item_id = i.id
                WHERE i.is_active AND (coalesce(s.qty,0) <= 0 OR (i.min_stock > 0 AND coalesce(s.qty,0) <= i.min_stock))
                ORDER BY coalesce(s.qty,0), i.name LIMIT 8");
            var pending = await c.QueryAsync(@"
                SELECT s.issued_to, i.name AS item, i.unit, s.qty - s.returned_qty - s.damaged_qty - s.lost_qty AS pending_qty, s.issue_date,
                       ((now() AT TIME ZONE 'Asia/Kolkata')::date - s.issue_date) AS days_pending,
                       (s.expected_return IS NOT NULL AND s.expected_return < (now() AT TIME ZONE 'Asia/Kolkata')::date) AS overdue
                FROM public.inv_issues s JOIN public.inv_items i ON i.id = s.item_id
                WHERE s.returnable AND s.returned_qty + s.damaged_qty + s.lost_qty < s.qty ORDER BY s.issue_date, s.id LIMIT 8");
            var recent = await c.QueryAsync(@"
                SELECT t.txn_date, t.txn_type, i.name AS item, i.unit, t.qty, t.ref_no, t.party, t.created_by
                FROM public.inv_transactions t JOIN public.inv_items i ON i.id = t.item_id ORDER BY t.id DESC LIMIT 10");
            var months = await c.QueryAsync(@"
                SELECT to_char(m, 'Mon YY') AS label,
                       coalesce((SELECT sum(qty) FROM public.inv_transactions t WHERE t.qty > 0 AND t.txn_type IN ('OPENING','INWARD','RETURN','ADJUST_IN')
                                 AND date_trunc('month', t.txn_date) = m),0) AS stock_in,
                       coalesce((SELECT -sum(qty) FROM public.inv_transactions t WHERE t.qty < 0 AND t.txn_type NOT IN ('TRANSFER_OUT')
                                 AND date_trunc('month', t.txn_date) = m),0) AS stock_out
                FROM generate_series(date_trunc('month', (now() AT TIME ZONE 'Asia/Kolkata')) - interval '5 months',
                                     date_trunc('month', (now() AT TIME ZONE 'Asia/Kolkata')), interval '1 month') m
                ORDER BY m");
            return new { cards, low, pending, recent, months };
        }

        public async Task<int> AlertCountAsync()
        {
            try
            {
                await using var c = Conn();
                return await c.ExecuteScalarAsync<int>(@"
                    SELECT count(*)::int FROM public.inv_items i
                    LEFT JOIN (SELECT item_id, sum(qty) qty FROM public.inv_stock GROUP BY item_id) s ON s.item_id = i.id
                    WHERE i.is_active AND (coalesce(s.qty,0) <= 0 OR (i.min_stock > 0 AND coalesce(s.qty,0) <= i.min_stock))");
            }
            catch { return 0; }
        }
    }
}
