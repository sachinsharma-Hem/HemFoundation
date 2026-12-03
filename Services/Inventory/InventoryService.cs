using Dapper;
using Npgsql;
using System.Data;

namespace HemFoundation.Services.Inventory
{
    /// <summary>
    /// Inventory Management: items, purchase, inward, issue, return, damage/lost, assets, transfer, adjustment.
    /// Every stock change locks the item row, checks the stock and writes one line in inv_transactions
    /// (the stock ledger) in the same database transaction, so stock can never go below zero.
    /// Tables: Data/Scripts/RunOnce_Inventory_2026_12_05.sql
    /// </summary>
    public partial class InventoryService
    {
        private readonly string _cs;
        private readonly ILogger<InventoryService> _logger;

        public InventoryService(IConfiguration config, ILogger<InventoryService> logger)
        {
            _cs = config.GetConnectionString("DefaultConnection") ?? "";
            _logger = logger;
        }

        public NpgsqlConnection Conn() => new(_cs);

        public static DateTime TodayIst => DateTime.UtcNow.AddMinutes(330).Date;

        public async Task<bool> ReadyAsync()
        {
            try
            {
                await using var c = Conn();
                return await c.ExecuteScalarAsync<bool>("SELECT to_regclass('public.inv_adjustments') IS NOT NULL");
            }
            catch { return false; }
        }

        // ------------------------------------------------------------------
        // Small checks
        // ------------------------------------------------------------------
        internal static void Need(bool ok, string message) { if (!ok) throw new InvError(message); }

        internal static string Clean(string? v, int max, string? label = null, bool required = false)
        {
            var s = (v ?? "").Trim();
            if (required && s.Length == 0) throw new InvError($"Please enter {label}.");
            if (s.Length > max) throw new InvError($"{label ?? "Text"} is too long ({max} letters at most).");
            return s;
        }

        internal static decimal Qty(decimal? q, string label = "quantity", bool allowZero = false)
        {
            if (q == null) throw new InvError($"Please enter the {label}.");
            if (q < 0 || (!allowZero && q == 0)) throw new InvError($"The {label} must be more than 0.");
            if (q > 9_999_999) throw new InvError($"The {label} is too large.");
            if (decimal.Round(q.Value, 2) != q.Value) throw new InvError($"The {label} can have at most 2 decimals.");
            return q.Value;
        }

        internal static DateTime Day(DateTime? d, string label = "date")
        {
            if (d == null) throw new InvError($"Please choose the {label}.");
            var day = d.Value.Date;
            if (day > TodayIst) throw new InvError($"The {label} cannot be in the future.");
            if (day.Year < 2000) throw new InvError($"Please choose a correct {label}.");
            return day;
        }

        internal static string Fmt(decimal q) => q == decimal.Truncate(q) ? q.ToString("0") : q.ToString("0.##");

        // ------------------------------------------------------------------
        // Stock primitives (call inside an open transaction)
        // ------------------------------------------------------------------
        internal record ItemLock(int Id, string Name, string Unit, bool IsAsset, decimal AvgCost, bool IsActive);

        /// <summary>Locks the item row so that stock changes for one item happen one after another.</summary>
        internal static async Task<ItemLock> LockItemAsync(IDbConnection c, IDbTransaction tx, int itemId)
        {
            var it = await c.QueryFirstOrDefaultAsync<ItemLock>(
                "SELECT id, name, unit, is_asset AS IsAsset, avg_cost AS AvgCost, is_active AS IsActive FROM public.inv_items WHERE id = @itemId FOR UPDATE",
                new { itemId }, tx);
            Need(it != null, "Item not found.");
            return it!;
        }

        internal static async Task CheckLocationAsync(IDbConnection c, IDbTransaction tx, int locationId)
        {
            Need(await c.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM public.inv_locations WHERE id = @locationId AND is_active)", new { locationId }, tx),
                "Please choose a store / location.");
        }

        internal static async Task<decimal> StockAtAsync(IDbConnection c, IDbTransaction? tx, int itemId, int locationId) =>
            await c.ExecuteScalarAsync<decimal?>("SELECT qty FROM public.inv_stock WHERE item_id = @itemId AND location_id = @locationId",
                new { itemId, locationId }, tx) ?? 0m;

        internal static async Task<decimal> TotalStockAsync(IDbConnection c, IDbTransaction? tx, int itemId) =>
            await c.ExecuteScalarAsync<decimal?>("SELECT sum(qty) FROM public.inv_stock WHERE item_id = @itemId", new { itemId }, tx) ?? 0m;

        /// <summary>Adds (delta &gt; 0) or removes (delta &lt; 0) stock at one place and writes the ledger line.</summary>
        internal static async Task MoveAsync(IDbConnection c, IDbTransaction tx, ItemLock item, int locationId, decimal delta,
            string type, DateTime date, string refType, int refId, string refNo, string? party, string? remarks, string by, decimal rate = 0)
        {
            await c.ExecuteAsync(@"INSERT INTO public.inv_stock (item_id, location_id, qty) VALUES (@itemId, @locationId, 0)
                                   ON CONFLICT (item_id, location_id) DO NOTHING", new { itemId = item.Id, locationId }, tx);
            decimal have = await c.ExecuteScalarAsync<decimal>(
                "SELECT qty FROM public.inv_stock WHERE item_id = @itemId AND location_id = @locationId FOR UPDATE",
                new { itemId = item.Id, locationId }, tx);
            if (have + delta < 0)
                throw new InvError($"Only {Fmt(have)} {item.Unit} of \"{item.Name}\" available at this location. You cannot take out {Fmt(-delta)}.");

            await c.ExecuteAsync(@"UPDATE public.inv_stock SET qty = qty + @delta, updated_at = (now() AT TIME ZONE 'Asia/Kolkata')
                                   WHERE item_id = @itemId AND location_id = @locationId", new { itemId = item.Id, locationId, delta }, tx);
            await c.ExecuteAsync(@"INSERT INTO public.inv_transactions
                    (txn_type, item_id, location_id, qty, rate, txn_date, ref_type, ref_id, ref_no, party, remarks, created_by)
                    VALUES (@type, @itemId, @locationId, @delta, @rate, @date::date, @refType, @refId, @refNo, @party, @remarks, @by)",
                new { type, itemId = item.Id, locationId, delta, rate = rate > 0 ? rate : item.AvgCost, date, refType, refId, refNo, party, remarks, by }, tx);
        }

        /// <summary>New weighted average rate after stock comes in at the given rate.</summary>
        internal static async Task UpdateAvgCostAsync(IDbConnection c, IDbTransaction tx, ItemLock item, decimal inQty, decimal rate)
        {
            if (rate <= 0) return;
            decimal before = await TotalStockAsync(c, tx, item.Id);
            decimal newAvg = before + inQty > 0 ? decimal.Round((item.AvgCost * before + rate * inQty) / (before + inQty), 2) : rate;
            await c.ExecuteAsync("UPDATE public.inv_items SET avg_cost = @newAvg WHERE id = @id", new { newAvg, id = item.Id }, tx);
        }

        internal static async Task<int> DefaultLocationAsync(IDbConnection c, IDbTransaction? tx = null) =>
            await c.ExecuteScalarAsync<int?>("SELECT id FROM public.inv_locations WHERE is_active ORDER BY is_default DESC, id LIMIT 1", null, tx)
            ?? throw new InvError("Please add a store / location first (Vendors & Locations).");

        public static string No(string prefix, int id) => prefix + "-" + id.ToString("00000");

        // ------------------------------------------------------------------
        // Paging helper
        // ------------------------------------------------------------------
        public record Page<T>(int Total, int PageNo, int PageSize, IEnumerable<T> Rows);

        internal async Task<Page<dynamic>> PageAsync(string sql, object param, string orderBy, int page, int size)
        {
            page = Math.Max(1, page);
            size = Math.Clamp(size, 5, 200);
            await using var c = Conn();
            var dp = new DynamicParameters(param);
            dp.Add("lim", size); dp.Add("off", (page - 1) * size);
            int total = await c.ExecuteScalarAsync<int>($"SELECT count(*) FROM ({sql}) t", dp);
            var rows = await c.QueryAsync($"SELECT * FROM ({sql}) t ORDER BY {orderBy} LIMIT @lim OFFSET @off", dp);
            return new Page<dynamic>(total, page, size, rows);
        }

        internal static string Like(string? q) => (q ?? "").Trim();
    }
}
