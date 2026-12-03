using ClosedXML.Excel;
using Dapper;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace HemFoundation.Services.Inventory
{
    /// <summary>The 15 inventory reports: one definition each, run with date range + search + paging, exported to Excel / PDF.</summary>
    public class InventoryReports
    {
        public record Col(string Field, string Header, string Kind = "text", bool Sum = false);

        public class Def
        {
            public string Key { get; init; } = "";
            public string Title { get; init; } = "";
            public string Icon { get; init; } = "bi-file-earmark-text";
            public string Info { get; init; } = "";
            /// <summary>Outer column the date range applies to; null when the SQL uses @from/@to itself or has no dates.</summary>
            public string? DateCol { get; init; }
            public bool InnerDates { get; init; }
            public string[] Search { get; init; } = Array.Empty<string>();
            public Col[] Cols { get; init; } = Array.Empty<Col>();
            public string Sql { get; init; } = "";
            public string Order { get; init; } = "1";
            public bool HasDates => DateCol != null || InnerDates;
        }

        private const string StockCte = "(SELECT item_id, sum(qty) qty FROM public.inv_stock GROUP BY item_id)";
        private const string Today = "(now() AT TIME ZONE 'Asia/Kolkata')::date";

        public static readonly IReadOnlyList<Def> All = new List<Def>
        {
            new() {
                Key = "current-stock", Title = "Current Stock Report", Icon = "bi-boxes",
                Info = "Stock available today for every active item, with value at average rate.",
                Search = new[] { "code", "item", "category", "status" },
                Cols = new Col[] { new("code","Item Code"), new("item","Item"), new("category","Category"), new("unit","Unit"),
                    new("available","Available","num",true), new("alert_qty","Alert Qty","num"), new("rate","Avg Rate","money"),
                    new("value","Stock Value","money",true), new("status","Status") },
                Sql = $@"SELECT i.item_code AS code, i.name AS item, coalesce(c.name,'') AS category, i.unit, coalesce(s.qty,0) AS available,
                            i.min_stock AS alert_qty, i.avg_cost AS rate, round(coalesce(s.qty,0)*i.avg_cost,2) AS value,
                            CASE WHEN coalesce(s.qty,0) <= 0 THEN 'Out of stock' WHEN i.min_stock > 0 AND coalesce(s.qty,0) <= i.min_stock THEN 'Low stock' ELSE 'In stock' END AS status
                         FROM public.inv_items i LEFT JOIN public.inv_categories c ON c.id = i.category_id LEFT JOIN {StockCte} s ON s.item_id = i.id
                         WHERE i.is_active",
                Order = "item" },
            new() {
                Key = "purchase", Title = "Purchase Report", Icon = "bi-cart-check", DateCol = "date",
                Info = "Every purchase with vendor, price, bill and how much is received.",
                Search = new[] { "no", "item", "vendor", "bill_no", "status" },
                Cols = new Col[] { new("date","Date","date"), new("no","Purchase No"), new("item","Item"), new("vendor","Vendor"), new("bill_no","Bill No"),
                    new("qty","Qty","num",true), new("rate","Rate","money"), new("amount","Amount","money",true), new("received","Received","num",true),
                    new("status","Status"), new("entered_by","Entered By") },
                Sql = @"SELECT p.purchase_date AS date, 'PUR-'||lpad(p.id::text,5,'0') AS no, i.name AS item, coalesce(v.name,'') AS vendor, coalesce(p.bill_no,'') AS bill_no,
                            p.qty, p.unit_price AS rate, p.total_amount AS amount, p.received_qty AS received,
                            CASE WHEN p.received_qty >= p.qty THEN 'Received' WHEN p.received_qty > 0 THEN 'Part received' ELSE 'Not received' END AS status,
                            p.created_by AS entered_by, p.id AS _id
                        FROM public.inv_purchases p JOIN public.inv_items i ON i.id = p.item_id LEFT JOIN public.inv_vendors v ON v.id = p.vendor_id",
                Order = "date DESC, _id DESC" },
            new() {
                Key = "inward", Title = "Inward Report", Icon = "bi-box-arrow-in-down", DateCol = "date",
                Info = "Stock received: when, how much, from which vendor and who received it.",
                Search = new[] { "no", "item", "vendor", "location", "received_by", "purchase_no" },
                Cols = new Col[] { new("date","Date","date"), new("no","Inward No"), new("item","Item"), new("vendor","Vendor"), new("location","Location"),
                    new("qty","Qty","num",true), new("rate","Rate","money"), new("received_by","Received By"), new("purchase_no","Purchase No"), new("challan_no","Challan") },
                Sql = @"SELECT w.inward_date AS date, 'INW-'||lpad(w.id::text,5,'0') AS no, i.name AS item, coalesce(v.name,'') AS vendor, l.name AS location,
                            w.qty, w.unit_price AS rate, w.received_by, CASE WHEN w.purchase_id IS NULL THEN '' ELSE 'PUR-'||lpad(w.purchase_id::text,5,'0') END AS purchase_no,
                            coalesce(w.challan_no,'') AS challan_no, w.id AS _id
                        FROM public.inv_inwards w JOIN public.inv_items i ON i.id = w.item_id JOIN public.inv_locations l ON l.id = w.location_id
                        LEFT JOIN public.inv_vendors v ON v.id = w.vendor_id",
                Order = "date DESC, _id DESC" },
            new() {
                Key = "outward", Title = "Outward Report", Icon = "bi-box-arrow-up", DateCol = "date",
                Info = "Everything issued: to whom, how much, when and why.",
                Search = new[] { "no", "item", "issued_to", "department", "purpose", "location" },
                Cols = new Col[] { new("date","Date","date"), new("no","Issue No"), new("item","Item"), new("issued_to","Issued To"), new("department","Department"),
                    new("qty","Qty","num",true), new("purpose","Purpose"), new("type","Type"), new("location","From"), new("issued_by","Issued By") },
                Sql = @"SELECT s.issue_date AS date, 'ISS-'||lpad(s.id::text,5,'0') AS no, i.name || coalesce(' ('||a.asset_tag||')','') AS item, s.issued_to,
                            coalesce(s.department,'') AS department, s.qty, s.purpose, CASE WHEN s.returnable THEN 'Returnable' ELSE 'Consumable' END AS type,
                            l.name AS location, s.created_by AS issued_by, s.id AS _id
                        FROM public.inv_issues s JOIN public.inv_items i ON i.id = s.item_id JOIN public.inv_locations l ON l.id = s.location_id
                        LEFT JOIN public.inv_assets a ON a.id = s.asset_id",
                Order = "date DESC, _id DESC" },
            new() {
                Key = "item-wise", Title = "Item-wise Stock Report", Icon = "bi-list-columns", InnerDates = true,
                Info = "For the chosen period: opening stock, stock in, stock out and closing stock of each item (transfers between places are not counted).",
                Search = new[] { "code", "item", "category" },
                Cols = new Col[] { new("code","Item Code"), new("item","Item"), new("category","Category"), new("unit","Unit"),
                    new("opening","Opening","num",true), new("stock_in","Stock In","num",true), new("stock_out","Stock Out","num",true), new("closing","Closing","num",true) },
                Sql = @"SELECT i.item_code AS code, i.name AS item, coalesce(c.name,'') AS category, i.unit,
                            coalesce(sum(t.qty) FILTER (WHERE @from::date IS NOT NULL AND t.txn_date < @from::date),0) AS opening,
                            coalesce(sum(t.qty) FILTER (WHERE t.qty > 0 AND t.txn_type NOT LIKE 'TRANSFER%'
                                     AND (@from::date IS NULL OR t.txn_date >= @from::date) AND (@to::date IS NULL OR t.txn_date <= @to::date)),0) AS stock_in,
                            coalesce(-sum(t.qty) FILTER (WHERE t.qty < 0 AND t.txn_type NOT LIKE 'TRANSFER%'
                                     AND (@from::date IS NULL OR t.txn_date >= @from::date) AND (@to::date IS NULL OR t.txn_date <= @to::date)),0) AS stock_out,
                            coalesce(sum(t.qty) FILTER (WHERE @to::date IS NULL OR t.txn_date <= @to::date),0) AS closing
                        FROM public.inv_items i LEFT JOIN public.inv_categories c ON c.id = i.category_id
                        LEFT JOIN public.inv_transactions t ON t.item_id = i.id
                        GROUP BY i.id, c.name",
                Order = "item" },
            new() {
                Key = "employee-wise", Title = "Employee-wise Issued Items", Icon = "bi-person-badge", InnerDates = true,
                Info = "Per person and item: how much was given, returned, damaged / lost and still pending (issues in the chosen period).",
                Search = new[] { "person", "department", "item" },
                Cols = new Col[] { new("person","Person"), new("department","Department"), new("item","Item"), new("issued","Issued","num",true),
                    new("returned","Returned","num",true), new("damaged_lost","Damaged / Lost","num",true), new("consumed","Consumed","num",true),
                    new("pending","Pending","num",true), new("last_issue","Last Issued","date") },
                Sql = @"SELECT min(s.issued_to) AS person, max(coalesce(s.department,'')) AS department, i.name AS item, sum(s.qty) AS issued,
                            sum(s.returned_qty) AS returned, sum(s.damaged_qty + s.lost_qty) AS damaged_lost,
                            sum(CASE WHEN s.returnable THEN 0 ELSE s.qty END) AS consumed,
                            sum(CASE WHEN s.returnable THEN s.qty - s.returned_qty - s.damaged_qty - s.lost_qty ELSE 0 END) AS pending,
                            max(s.issue_date) AS last_issue
                        FROM public.inv_issues s JOIN public.inv_items i ON i.id = s.item_id
                        WHERE (@from::date IS NULL OR s.issue_date >= @from::date) AND (@to::date IS NULL OR s.issue_date <= @to::date)
                        GROUP BY lower(trim(s.issued_to)), i.id",
                Order = "person, item" },
            new() {
                Key = "pending-return", Title = "Pending Return Report", Icon = "bi-hourglass-split", DateCol = "issue_date",
                Info = "Items still with people, how long they have been pending and whether they are overdue.",
                Search = new[] { "no", "person", "department", "item" },
                Cols = new Col[] { new("issue_date","Issued On","date"), new("no","Issue No"), new("person","Person"), new("phone","Phone"), new("department","Department"),
                    new("item","Item"), new("issued","Issued","num",true), new("back","Returned","num",true), new("pending","Pending","num",true),
                    new("days","Days Pending","num"), new("expected","Expected Back","date"), new("overdue","Overdue") },
                Sql = $@"SELECT s.issue_date, 'ISS-'||lpad(s.id::text,5,'0') AS no, s.issued_to AS person, coalesce(s.issued_to_phone,'') AS phone,
                            coalesce(s.department,'') AS department, i.name || coalesce(' ('||a.asset_tag||')','') AS item, s.qty AS issued,
                            s.returned_qty + s.damaged_qty + s.lost_qty AS back, s.qty - s.returned_qty - s.damaged_qty - s.lost_qty AS pending,
                            ({Today} - s.issue_date) AS days, s.expected_return AS expected,
                            CASE WHEN s.expected_return < {Today} THEN 'Yes' ELSE 'No' END AS overdue, s.id AS _id
                         FROM public.inv_issues s JOIN public.inv_items i ON i.id = s.item_id LEFT JOIN public.inv_assets a ON a.id = s.asset_id
                         WHERE s.returnable AND s.returned_qty + s.damaged_qty + s.lost_qty < s.qty",
                Order = "issue_date, _id" },
            new() {
                Key = "return-history", Title = "Return History", Icon = "bi-arrow-counterclockwise", DateCol = "date",
                Info = "Every return: good, damaged and lost quantity, who received it and the condition.",
                Search = new[] { "no", "issue_no", "person", "item", "received_by" },
                Cols = new Col[] { new("date","Return Date","date"), new("no","Return No"), new("issue_no","Issue No"), new("issued_on","Issued On","date"),
                    new("person","Person"), new("item","Item"), new("good","Good","num",true), new("damaged","Damaged","num",true), new("lost","Lost","num",true),
                    new("received_by","Received By"), new("condition","Condition") },
                Sql = @"SELECT r.return_date AS date, 'RET-'||lpad(r.id::text,5,'0') AS no, 'ISS-'||lpad(s.id::text,5,'0') AS issue_no, s.issue_date AS issued_on,
                            s.issued_to AS person, i.name || coalesce(' ('||a.asset_tag||')','') AS item, r.qty_good AS good, r.qty_damaged AS damaged, r.qty_lost AS lost,
                            r.received_by, coalesce(r.condition,'') AS condition, r.id AS _id
                        FROM public.inv_returns r JOIN public.inv_issues s ON s.id = r.issue_id JOIN public.inv_items i ON i.id = s.item_id
                        LEFT JOIN public.inv_assets a ON a.id = s.asset_id",
                Order = "date DESC, _id DESC" },
            new() {
                Key = "damage", Title = "Damaged / Lost Stock Report", Icon = "bi-exclamation-octagon", DateCol = "date",
                Info = "Damaged, missing and lost stock, from the store or from returns, with value.",
                Search = new[] { "no", "item", "kind", "source", "person", "remarks" },
                Cols = new Col[] { new("date","Date","date"), new("no","Entry No"), new("item","Item"), new("kind","Type"), new("qty","Qty","num",true),
                    new("value","Value","money",true), new("source","Source"), new("person","Person"), new("location","Location"), new("remarks","Remarks") },
                Sql = @"SELECT d.report_date AS date, 'DMG-'||lpad(d.id::text,5,'0') AS no, i.name || coalesce(' ('||a.asset_tag||')','') AS item, d.kind, d.qty,
                            round(d.qty*i.avg_cost,2) AS value, d.source, coalesce(d.person,'') AS person, l.name AS location, coalesce(d.remarks,'') AS remarks, d.id AS _id
                        FROM public.inv_damages d JOIN public.inv_items i ON i.id = d.item_id JOIN public.inv_locations l ON l.id = d.location_id
                        LEFT JOIN public.inv_assets a ON a.id = d.asset_id",
                Order = "date DESC, _id DESC" },
            new() {
                Key = "low-stock", Title = "Low Stock Report", Icon = "bi-bell",
                Info = "Items at or below their alert quantity, and items out of stock, with the reorder quantity.",
                Search = new[] { "code", "item", "category", "status" },
                Cols = new Col[] { new("code","Item Code"), new("item","Item"), new("category","Category"), new("unit","Unit"), new("available","Available","num"),
                    new("alert_qty","Alert Qty","num"), new("reorder_qty","Reorder Qty","num"), new("status","Status") },
                Sql = $@"SELECT i.item_code AS code, i.name AS item, coalesce(c.name,'') AS category, i.unit, coalesce(s.qty,0) AS available, i.min_stock AS alert_qty,
                            i.reorder_qty, CASE WHEN coalesce(s.qty,0) <= 0 THEN 'Out of stock' ELSE 'Low stock' END AS status
                         FROM public.inv_items i LEFT JOIN public.inv_categories c ON c.id = i.category_id LEFT JOIN {StockCte} s ON s.item_id = i.id
                         WHERE i.is_active AND (coalesce(s.qty,0) <= 0 OR (i.min_stock > 0 AND coalesce(s.qty,0) <= i.min_stock))",
                Order = "status DESC, available, item" },
            new() {
                Key = "ledger", Title = "Stock Ledger", Icon = "bi-journal-text", DateCol = "date",
                Info = "Every stock movement in date order with the running balance of the item. Search an item name to see its full ledger.",
                Search = new[] { "item", "type", "ref_no", "party", "location" },
                Cols = new Col[] { new("date","Date","date"), new("type","Transaction"), new("ref_no","Ref No"), new("item","Item"), new("location","Location"),
                    new("party","Party / Person"), new("qty_in","In","num",true), new("qty_out","Out","num",true), new("balance","Balance","num"), new("done_by","By") },
                Sql = @"SELECT t.txn_date AS date,
                            CASE t.txn_type WHEN 'OPENING' THEN 'Opening' WHEN 'INWARD' THEN 'Inward' WHEN 'ISSUE' THEN 'Issue' WHEN 'RETURN' THEN 'Return'
                                 WHEN 'DAMAGED' THEN 'Damaged' WHEN 'LOST' THEN 'Lost' WHEN 'MISSING' THEN 'Missing' WHEN 'TRANSFER_OUT' THEN 'Transfer out'
                                 WHEN 'TRANSFER_IN' THEN 'Transfer in' WHEN 'ADJUST_IN' THEN 'Adjustment +' WHEN 'ADJUST_OUT' THEN 'Adjustment -' ELSE t.txn_type END AS type,
                            coalesce(t.ref_no,'') AS ref_no, i.name AS item, l.name AS location, coalesce(t.party,'') AS party,
                            CASE WHEN t.qty > 0 THEN t.qty ELSE 0 END AS qty_in, CASE WHEN t.qty < 0 THEN -t.qty ELSE 0 END AS qty_out,
                            sum(t.qty) OVER (PARTITION BY t.item_id ORDER BY t.txn_date, t.id) AS balance, coalesce(t.created_by,'') AS done_by, t.id AS _id
                        FROM public.inv_transactions t JOIN public.inv_items i ON i.id = t.item_id JOIN public.inv_locations l ON l.id = t.location_id",
                Order = "date, _id" },
            new() {
                Key = "asset-register", Title = "Asset Register", Icon = "bi-laptop",
                Info = "Every asset with serial number, status, current holder and warranty.",
                Search = new[] { "tag", "item", "serial", "brand", "model", "status", "holder", "location" },
                Cols = new Col[] { new("tag","Asset Tag"), new("item","Item"), new("serial","Serial No"), new("brand","Brand"), new("model","Model"),
                    new("status","Status"), new("holder","With"), new("location","Location"), new("purchase_date","Purchased","date"),
                    new("price","Price","money",true), new("warranty","Warranty Till","date") },
                Sql = @"SELECT a.asset_tag AS tag, i.name AS item, coalesce(a.serial_no,'') AS serial, coalesce(a.brand,'') AS brand, coalesce(a.model,'') AS model,
                            a.status, coalesce(a.current_holder,'') AS holder, coalesce(l.name,'') AS location, a.purchase_date, a.purchase_price AS price, a.warranty_till AS warranty
                        FROM public.inv_assets a JOIN public.inv_items i ON i.id = a.item_id LEFT JOIN public.inv_locations l ON l.id = a.location_id",
                Order = "tag" },
            new() {
                Key = "asset-history", Title = "Asset Assignment History", Icon = "bi-clock-history", DateCol = "assigned",
                Info = "Who had which asset, from when to when, and its condition when given and when returned.",
                Search = new[] { "tag", "item", "serial", "assigned_to", "department" },
                Cols = new Col[] { new("tag","Asset Tag"), new("item","Item"), new("serial","Serial No"), new("assigned_to","Assigned To"), new("department","Department"),
                    new("assigned","Given On","date"), new("returned","Returned On","date"), new("days","Days","num"), new("condition_out","Condition (given)"),
                    new("condition_in","Condition (returned)") },
                Sql = $@"SELECT a.asset_tag AS tag, i.name AS item, coalesce(a.serial_no,'') AS serial, x.assigned_to, coalesce(x.department,'') AS department,
                            x.assigned_date AS assigned, x.returned_date AS returned, (coalesce(x.returned_date, {Today}) - x.assigned_date) AS days,
                            coalesce(x.condition_out,'') AS condition_out, coalesce(x.condition_in, CASE WHEN x.returned_date IS NULL THEN 'Still with person' ELSE '' END) AS condition_in,
                            x.id AS _id
                         FROM public.inv_asset_assignments x JOIN public.inv_assets a ON a.id = x.asset_id JOIN public.inv_items i ON i.id = a.item_id",
                Order = "assigned DESC, _id DESC" },
            new() {
                Key = "transfer", Title = "Stock Transfer Report", Icon = "bi-arrow-left-right", DateCol = "date",
                Info = "Stock moved from one store / department / branch to another.",
                Search = new[] { "no", "item", "from_location", "to_location", "remarks" },
                Cols = new Col[] { new("date","Date","date"), new("no","Transfer No"), new("item","Item"), new("from_location","From"), new("to_location","To"),
                    new("qty","Qty","num",true), new("remarks","Remarks"), new("done_by","By") },
                Sql = @"SELECT t.transfer_date AS date, 'TRF-'||lpad(t.id::text,5,'0') AS no, i.name AS item, f.name AS from_location, o.name AS to_location,
                            t.qty, coalesce(t.remarks,'') AS remarks, coalesce(t.created_by,'') AS done_by, t.id AS _id
                        FROM public.inv_transfers t JOIN public.inv_items i ON i.id = t.item_id
                        JOIN public.inv_locations f ON f.id = t.from_location_id JOIN public.inv_locations o ON o.id = t.to_location_id",
                Order = "date DESC, _id DESC" },
            new() {
                Key = "monthly", Title = "Monthly Inventory Report", Icon = "bi-calendar3", InnerDates = true,
                Info = "Month by month: purchases, stock in, issued, returned, damaged / lost, adjustments and closing stock (last 12 months when no dates are chosen).",
                Search = new[] { "month" },
                Cols = new Col[] { new("month","Month"), new("purchased","Purchased Qty","num",true), new("purchase_value","Purchase Value","money",true),
                    new("inward","Inward Qty","num",true), new("issued","Issued Qty","num",true), new("returned","Returned Qty","num",true),
                    new("damaged_lost","Damaged / Lost","num",true), new("adjusted","Adjustment (+/-)","num",true), new("closing","Closing Stock","num") },
                Sql = $@"SELECT to_char(m, 'Mon YYYY') AS month, m AS _m,
                            coalesce((SELECT sum(qty) FROM public.inv_purchases p WHERE date_trunc('month', p.purchase_date) = m),0) AS purchased,
                            coalesce((SELECT sum(total_amount) FROM public.inv_purchases p WHERE date_trunc('month', p.purchase_date) = m),0) AS purchase_value,
                            coalesce((SELECT sum(qty) FROM public.inv_transactions t WHERE t.txn_type IN ('OPENING','INWARD') AND date_trunc('month', t.txn_date) = m),0) AS inward,
                            coalesce((SELECT -sum(qty) FROM public.inv_transactions t WHERE t.txn_type = 'ISSUE' AND date_trunc('month', t.txn_date) = m),0) AS issued,
                            coalesce((SELECT sum(qty) FROM public.inv_transactions t WHERE t.txn_type = 'RETURN' AND date_trunc('month', t.txn_date) = m),0) AS returned,
                            coalesce((SELECT sum(qty) FROM public.inv_damages d WHERE date_trunc('month', d.report_date) = m),0) AS damaged_lost,
                            coalesce((SELECT sum(qty) FROM public.inv_transactions t WHERE t.txn_type LIKE 'ADJUST%' AND date_trunc('month', t.txn_date) = m),0) AS adjusted,
                            coalesce((SELECT sum(qty) FROM public.inv_transactions t WHERE t.txn_date < m + interval '1 month'),0) AS closing
                         FROM generate_series(date_trunc('month', coalesce(@from::date, ({Today} - interval '11 months')::date)),
                                              date_trunc('month', coalesce(@to::date, {Today})), interval '1 month') m",
                Order = "_m DESC" },
        };

        public static Def? Find(string key) => All.FirstOrDefault(d => d.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

        public record Result(Def Def, int Total, List<IDictionary<string, object?>> Rows, IDictionary<string, object?> Totals);

        private readonly InventoryService _svc;
        public InventoryReports(InventoryService svc) { _svc = svc; }

        public async Task<Result> RunAsync(Def d, DateTime? from, DateTime? to, string? q, int page, int size, bool all = false)
        {
            if (from != null && to != null && from > to) (from, to) = (to, from);
            string where = "WHERE (@q = '' OR concat_ws(' ', " + string.Join(", ", d.Search.Select(s => "t." + s + "::text")) + ") ILIKE '%'||@q||'%')";
            if (d.DateCol != null)
                where += $" AND (@from::date IS NULL OR t.{d.DateCol} >= @from::date) AND (@to::date IS NULL OR t.{d.DateCol} <= @to::date)";

            var p = new DynamicParameters();
            p.Add("q", (q ?? "").Trim()); p.Add("from", from?.Date); p.Add("to", to?.Date);
            size = all ? 20000 : Math.Clamp(size, 10, 200);
            page = Math.Max(1, page);
            p.Add("lim", size); p.Add("off", all ? 0 : (page - 1) * size);

            string sums = string.Join("", d.Cols.Where(c => c.Sum).Select(c => $", sum(t.{c.Field}) AS {c.Field}"));
            await using var c = _svc.Conn();
            var head = (IDictionary<string, object?>)await c.QueryFirstAsync($"SELECT count(*)::int AS _n{sums} FROM ({d.Sql}) t {where}", p);
            int total = Convert.ToInt32(head["_n"]);
            head.Remove("_n");
            var rows = (await c.QueryAsync($"SELECT * FROM ({d.Sql}) t {where} ORDER BY {d.Order} LIMIT @lim OFFSET @off", p))
                .Select(r => (IDictionary<string, object?>)r).ToList();
            return new Result(d, total, rows, head);
        }

        // ------------------------------------------------------------------
        // Export
        // ------------------------------------------------------------------
        public static string Text(object? v, string kind) => v switch
        {
            null => "",
            DateTime dt => dt.ToString("dd-MM-yyyy"),
            DateOnly dd => dd.ToString("dd-MM-yyyy"),
            decimal m when kind == "money" => m.ToString("#,##0.00"),
            decimal n => n == decimal.Truncate(n) ? n.ToString("#,##0") : n.ToString("#,##0.##"),
            bool b => b ? "Yes" : "No",
            _ => v.ToString() ?? ""
        };

        public static string FilterLine(DateTime? from, DateTime? to, string? q)
        {
            var parts = new List<string>();
            if (from != null || to != null) parts.Add($"Period: {(from?.ToString("dd-MM-yyyy") ?? "start")} to {(to?.ToString("dd-MM-yyyy") ?? "today")}");
            if (!string.IsNullOrWhiteSpace(q)) parts.Add($"Search: \"{q.Trim()}\"");
            parts.Add("Generated: " + DateTime.UtcNow.AddMinutes(330).ToString("dd-MM-yyyy hh:mm tt") + " IST");
            return string.Join("   |   ", parts);
        }

        public static byte[] ToExcel(Result r, string filterLine)
        {
            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add(r.Def.Title.Length > 31 ? r.Def.Title[..31] : r.Def.Title);
            int n = r.Def.Cols.Length;
            ws.Cell(1, 1).Value = "HEMA Foundation – " + r.Def.Title;
            ws.Range(1, 1, 1, n).Merge().Style.Font.SetBold().Font.SetFontSize(14);
            ws.Cell(2, 1).Value = filterLine;
            ws.Range(2, 1, 2, n).Merge().Style.Font.SetFontColor(XLColor.Gray);
            for (int i = 0; i < n; i++)
            {
                var cell = ws.Cell(4, i + 1);
                cell.Value = r.Def.Cols[i].Header;
                cell.Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#4B2C73")).Font.SetFontColor(XLColor.White);
            }
            int row = 5;
            foreach (var d in r.Rows)
            {
                for (int i = 0; i < n; i++)
                {
                    var col = r.Def.Cols[i];
                    d.TryGetValue(col.Field, out var v);
                    var cell = ws.Cell(row, i + 1);
                    switch (v)
                    {
                        case decimal m: cell.Value = m; cell.Style.NumberFormat.Format = col.Kind == "money" ? "#,##0.00" : "#,##0.##"; break;
                        case int k: cell.Value = k; break;
                        case long l: cell.Value = l; break;
                        case DateTime dt: cell.Value = dt; cell.Style.DateFormat.Format = "dd-mm-yyyy"; break;
                        case DateOnly dd: cell.Value = dd.ToDateTime(TimeOnly.MinValue); cell.Style.DateFormat.Format = "dd-mm-yyyy"; break;
                        default: cell.Value = Text(v, col.Kind); break;
                    }
                }
                row++;
            }
            if (r.Def.Cols.Any(c => c.Sum) && r.Rows.Count > 0)
            {
                ws.Cell(row, 1).Value = "Total";
                for (int i = 0; i < n; i++)
                    if (r.Def.Cols[i].Sum && r.Totals.TryGetValue(r.Def.Cols[i].Field, out var t) && t is decimal m)
                    {
                        ws.Cell(row, i + 1).Value = m;
                        ws.Cell(row, i + 1).Style.NumberFormat.Format = r.Def.Cols[i].Kind == "money" ? "#,##0.00" : "#,##0.##";
                    }
                ws.Range(row, 1, row, n).Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#F1F5F9"));
            }
            ws.Range(4, 1, Math.Max(4, row), n).Style.Border.SetOutsideBorder(XLBorderStyleValues.Thin).Border.SetInsideBorder(XLBorderStyleValues.Hair);
            ws.Columns().AdjustToContents(4, Math.Max(4, row));
            foreach (var col in ws.ColumnsUsed()) if (col.Width > 45) col.Width = 45;
            ws.SheetView.FreezeRows(4);
            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return ms.ToArray();
        }

        public static byte[] ToPdf(Result r, string filterLine)
        {
            QuestPDF.Settings.License = LicenseType.Community;
            var cols = r.Def.Cols;
            float font = cols.Length > 9 ? 7f : 8f;
            return Document.Create(doc =>
            {
                doc.Page(page =>
                {
                    page.Size(PageSizes.A4.Landscape());
                    page.Margin(22);
                    page.DefaultTextStyle(t => t.FontSize(font));
                    page.Header().Column(h =>
                    {
                        h.Item().Text("HEMA Foundation – " + r.Def.Title).FontSize(14).Bold().FontColor("#4B2C73");
                        h.Item().Text(filterLine).FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                        h.Item().PaddingBottom(6);
                    });
                    page.Content().Table(t =>
                    {
                        t.ColumnsDefinition(cd =>
                        {
                            foreach (var c in cols)
                            {
                                if (c.Kind is "num" or "money") cd.RelativeColumn(0.8f);
                                else if (c.Kind == "date") cd.RelativeColumn(0.9f);
                                else cd.RelativeColumn(1.4f);
                            }
                        });
                        t.Header(hd =>
                        {
                            foreach (var c in cols)
                                hd.Cell().Background("#4B2C73").Padding(3).Text(c.Header).FontColor(Colors.White).Bold();
                        });
                        int i = 0;
                        foreach (var row in r.Rows)
                        {
                            string bg = i++ % 2 == 0 ? "#FFFFFF" : "#F8FAFC";
                            foreach (var c in cols)
                            {
                                row.TryGetValue(c.Field, out var v);
                                var cell = t.Cell().Background(bg).BorderBottom(0.5f).BorderColor("#E2E8F0").Padding(3);
                                if (c.Kind is "num" or "money") cell.AlignRight().Text(Text(v, c.Kind));
                                else cell.Text(Text(v, c.Kind));
                            }
                        }
                        if (cols.Any(c => c.Sum) && r.Rows.Count > 0)
                        {
                            bool first = true;
                            foreach (var c in cols)
                            {
                                var cell = t.Cell().Background("#F1F5F9").Padding(3);
                                if (first) { cell.Text("Total").Bold(); first = false; continue; }
                                string txt = c.Sum && r.Totals.TryGetValue(c.Field, out var v) ? Text(v, c.Kind) : "";
                                cell.AlignRight().Text(txt).Bold();
                            }
                        }
                    });
                    page.Footer().AlignRight().Text(x =>
                    {
                        x.Span("Rows: " + r.Total + "    Page ");
                        x.CurrentPageNumber();
                        x.Span(" of ");
                        x.TotalPages();
                    });
                });
            }).GeneratePdf();
        }
    }
}
