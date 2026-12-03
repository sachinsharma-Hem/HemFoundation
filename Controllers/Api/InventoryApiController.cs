using HemFoundation.Services.Inventory;
using Microsoft.AspNetCore.Mvc;

namespace HemFoundation.Controllers.Api
{
    /// <summary>
    /// Inventory Management API (admin login only). Every call checks the admin's rights on the
    /// matching "/Inventory/..." menu from Role &amp; Rights: View to read, Add to create, Edit to change,
    /// Export / Print for reports.
    /// </summary>
    [Route("api/inventory")]
    [ApiController]
    public class InventoryApiController : ControllerBase
    {
        private readonly InventoryService _svc;
        private readonly InventoryReports _reports;
        private readonly InventoryAccess _access;
        private readonly InventoryFiles _files;
        private readonly ILogger<InventoryApiController> _logger;

        public InventoryApiController(InventoryService svc, InventoryReports reports, InventoryAccess access, InventoryFiles files, ILogger<InventoryApiController> logger)
        {
            _svc = svc; _reports = reports; _access = access; _files = files; _logger = logger;
        }

        private IActionResult Fail(int status, string message) => StatusCode(status, new { success = false, message });
        private string Me => InventoryAccess.UserName(HttpContext);

        /// <summary>Checks login, the table, the right; then runs the work and turns input mistakes into a 400 message.</summary>
        private async Task<IActionResult> Run(string page, InvAction action, Func<Task<IActionResult>> work)
        {
            if (!InventoryAccess.IsAdmin(HttpContext)) return Fail(401, "Please log in with an admin account.");
            if (action != InvAction.View && action != InvAction.Export && action != InvAction.Print && !Request.Headers.ContainsKey("X-Requested-With"))
                return Fail(400, "Invalid request.");
            if (!await _access.CanAsync(HttpContext, page, action))
                return Fail(403, $"You do not have the {action.ToString().ToLowerInvariant()} right for this inventory page. Ask the admin to give it in Role rights.");
            if (!await _svc.ReadyAsync())
                return Fail(409, "Inventory tables are not created yet. Please run Data/Scripts/RunOnce_Inventory_2026_12_05.sql once.");
            try
            {
                return await work();
            }
            catch (InvError ex)
            {
                return Fail(400, ex.Message);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Inventory {Page} {Action} failed", page, action);
                return Fail(500, "Something went wrong. Please try again.");
            }
        }

        private IActionResult Ok(object data) => base.Ok(new { success = true, data });
        private IActionResult Saved(int id, string message) => base.Ok(new { success = true, id, message });

        // ------------------------------------------------------------------
        // Common
        // ------------------------------------------------------------------
        [HttpGet("meta")]
        public async Task<IActionResult> Meta()
        {
            if (!InventoryAccess.IsAdmin(HttpContext)) return Fail(401, "Please log in with an admin account.");
            var rights = await _access.RightsAsync(HttpContext);
            bool ready = await _svc.ReadyAsync();
            if (!ready) return base.Ok(new { success = true, ready, rights, me = Me });
            return base.Ok(new
            {
                success = true,
                ready,
                rights,
                me = Me,
                today = InventoryService.TodayIst.ToString("yyyy-MM-dd"),
                alerts = await _svc.AlertCountAsync(),
                categories = await _svc.MastersAsync("categories", true),
                locations = await _svc.MastersAsync("locations", true),
                vendors = await _svc.MastersAsync("vendors", true),
                items = await _svc.ItemPickListAsync(),
                reports = InventoryReports.All.Select(r => new { r.Key, r.Title, r.Icon, r.Info, r.HasDates })
            });
        }

        [HttpGet("dashboard")]
        public Task<IActionResult> Dashboard() => Run("dashboard", InvAction.View, async () => Ok(await _svc.DashboardAsync()));

        [HttpGet("people")]
        public Task<IActionResult> People([FromQuery] string? q) => Run("issue", InvAction.View, async () => Ok(await _svc.PeopleAsync(q)));

        // ------------------------------------------------------------------
        // Masters
        // ------------------------------------------------------------------
        [HttpGet("masters/{kind}")]
        public Task<IActionResult> Masters(string kind) => Run("masters", InvAction.View, async () => Ok(await _svc.MastersAsync(kind, false)));

        [HttpPost("masters/{kind}")]
        public Task<IActionResult> AddMaster(string kind, [FromBody] InvMasterDto d) =>
            Run(kind == "categories" ? "items" : "masters", InvAction.Add, async () => Saved(await _svc.SaveMasterAsync(kind, null, d, Me), "Saved."));

        [HttpPut("masters/{kind}/{id:int}")]
        public Task<IActionResult> EditMaster(string kind, int id, [FromBody] InvMasterDto d) =>
            Run(kind == "categories" ? "items" : "masters", InvAction.Edit, async () => Saved(await _svc.SaveMasterAsync(kind, id, d, Me), "Saved."));

        // ------------------------------------------------------------------
        // Items
        // ------------------------------------------------------------------
        [HttpGet("items")]
        public Task<IActionResult> Items([FromQuery(Name = "")] InvListQuery q) => Run("items", InvAction.View, async () => Ok(await _svc.ItemsAsync(q)));

        [HttpGet("items/{id:int}")]
        public Task<IActionResult> Item(int id) => Run("items", InvAction.View, async () =>
            await _svc.ItemAsync(id) is { } item ? Ok(item) : Fail(404, "Item not found."));

        [HttpGet("items/{id:int}/availability")]
        public async Task<IActionResult> Availability(int id)
        {
            // used by issue, transfer, damage, adjustment forms: any of those pages is enough
            if (!InventoryAccess.IsAdmin(HttpContext)) return Fail(401, "Please log in with an admin account.");
            var r = await _access.RightsAsync(HttpContext);
            if (!new[] { "issue", "transfers", "damage", "adjustments", "items", "assets" }.Any(k => r[k].View)) return Fail(403, "No right.");
            return Ok(await _svc.AvailabilityAsync(id));
        }

        [HttpPost("items")]
        [RequestSizeLimit(12 * 1024 * 1024)]
        public Task<IActionResult> AddItem([FromForm] InvItemDto d) => Run("items", InvAction.Add, async () =>
        {
            string? img = await _files.SaveAsync(d.Image, "items", false);
            return Saved(await _svc.SaveItemAsync(null, d, img, Me), "Item added.");
        });

        [HttpPut("items/{id:int}")]
        [RequestSizeLimit(12 * 1024 * 1024)]
        public Task<IActionResult> EditItem(int id, [FromForm] InvItemDto d) => Run("items", d.IsActive == false ? InvAction.Delete : InvAction.Edit, async () =>
        {
            string? img = await _files.SaveAsync(d.Image, "items", false);
            return Saved(await _svc.SaveItemAsync(id, d, img, Me), "Item saved.");
        });

        [HttpPut("items/{id:int}/alert")]
        public Task<IActionResult> Alert(int id, [FromBody] InvAlertDto d) => Run("lowstock", InvAction.Edit, async () =>
        {
            await _svc.SaveAlertAsync(id, d, Me);
            return Saved(id, "Alert quantity saved.");
        });

        // ------------------------------------------------------------------
        // Purchase / inward
        // ------------------------------------------------------------------
        [HttpGet("purchases")]
        public Task<IActionResult> Purchases([FromQuery(Name = "")] InvListQuery q) => Run("purchases", InvAction.View, async () => Ok(await _svc.PurchasesAsync(q)));

        [HttpPost("purchases")]
        [RequestSizeLimit(12 * 1024 * 1024)]
        public Task<IActionResult> AddPurchase([FromForm] InvPurchaseDto d) => Run("purchases", InvAction.Add, async () =>
        {
            string? bill = await _files.SaveAsync(d.Bill, "bills", true);
            int id = await _svc.AddPurchaseAsync(d, bill, Me);
            return Saved(id, d.ReceiveNow ? $"Purchase {InventoryService.No("PUR", id)} saved and stock added." : $"Purchase {InventoryService.No("PUR", id)} saved. Record the stock on Stock Inward when it arrives.");
        });

        [HttpGet("purchases/pending")]
        public Task<IActionResult> PendingPurchases() => Run("inward", InvAction.View, async () => Ok(await _svc.PendingPurchasesAsync()));

        [HttpGet("inwards")]
        public Task<IActionResult> Inwards([FromQuery(Name = "")] InvListQuery q) => Run("inward", InvAction.View, async () => Ok(await _svc.InwardsAsync(q)));

        [HttpPost("inwards")]
        public Task<IActionResult> AddInward([FromBody] InvInwardDto d) => Run("inward", InvAction.Add, async () =>
        {
            int id = await _svc.AddInwardAsync(d, Me);
            return Saved(id, $"Inward {InventoryService.No("INW", id)} saved. Stock updated.");
        });

        // ------------------------------------------------------------------
        // Issue / return / pending
        // ------------------------------------------------------------------
        [HttpGet("issues")]
        public Task<IActionResult> Issues([FromQuery(Name = "")] InvListQuery q) => Run("issue", InvAction.View, async () => Ok(await _svc.IssuesAsync(q)));

        [HttpPost("issues")]
        [RequestSizeLimit(12 * 1024 * 1024)]
        public Task<IActionResult> AddIssue([FromForm] InvIssueDto d) => Run("issue", InvAction.Add, async () =>
        {
            string? photo = await _files.SaveAsync(d.Photo, "issue", false);
            int id = await _svc.AddIssueAsync(d, photo, Me);
            return Saved(id, $"Issued. Entry {InventoryService.No("ISS", id)}.");
        });

        [HttpGet("returns")]
        public Task<IActionResult> Returns([FromQuery(Name = "")] InvListQuery q) => Run("returns", InvAction.View, async () => Ok(await _svc.ReturnsAsync(q)));

        [HttpPost("returns")]
        [RequestSizeLimit(12 * 1024 * 1024)]
        public Task<IActionResult> AddReturn([FromForm] InvReturnDto d) => Run("returns", InvAction.Add, async () =>
        {
            string? photo = await _files.SaveAsync(d.Photo, "return", false);
            int id = await _svc.AddReturnAsync(d, photo, Me);
            return Saved(id, $"Return {InventoryService.No("RET", id)} saved.");
        });

        [HttpGet("pending")]
        public async Task<IActionResult> Pending([FromQuery(Name = "")] InvListQuery q)
        {
            // the Return page also lists pending entries to pick from
            var r = await _access.RightsAsync(HttpContext);
            string page = r["pending"].View ? "pending" : "returns";
            return await Run(page, InvAction.View, async () => Ok(await _svc.PendingAsync(q)));
        }

        [HttpGet("pending/people")]
        public Task<IActionResult> PendingPeople([FromQuery] string? q) => Run("pending", InvAction.View, async () => Ok(await _svc.PendingByPersonAsync(q)));

        // ------------------------------------------------------------------
        // Damage / assets / transfer / adjustment / low stock
        // ------------------------------------------------------------------
        [HttpGet("damages")]
        public Task<IActionResult> Damages([FromQuery(Name = "")] InvListQuery q) => Run("damage", InvAction.View, async () => Ok(await _svc.DamagesAsync(q)));

        [HttpPost("damages")]
        [RequestSizeLimit(12 * 1024 * 1024)]
        public Task<IActionResult> AddDamage([FromForm] InvDamageDto d) => Run("damage", InvAction.Add, async () =>
        {
            string? photo = await _files.SaveAsync(d.Photo, "damage", false);
            int id = await _svc.AddDamageAsync(d, photo, Me);
            return Saved(id, $"Recorded as {d.Kind}. Entry {InventoryService.No("DMG", id)}.");
        });

        [HttpGet("assets")]
        public Task<IActionResult> Assets([FromQuery(Name = "")] InvListQuery q) => Run("assets", InvAction.View, async () => Ok(await _svc.AssetsAsync(q)));

        [HttpGet("assets/in-stock/{itemId:int}")]
        public Task<IActionResult> AssetsInStock(int itemId) => Run("issue", InvAction.View, async () => Ok(await _svc.AssetsInStockAsync(itemId)));

        [HttpGet("assets/{id:int}/history")]
        public Task<IActionResult> AssetHistory(int id) => Run("assets", InvAction.View, async () => Ok(await _svc.AssetHistoryAsync(id)));

        [HttpPost("assets")]
        public Task<IActionResult> AddAsset([FromBody] InvAssetDto d) => Run("assets", InvAction.Add, async () =>
            Saved(await _svc.SaveAssetAsync(null, d, Me), "Asset registered."));

        [HttpPut("assets/{id:int}")]
        public Task<IActionResult> EditAsset(int id, [FromBody] InvAssetDto d) => Run("assets", InvAction.Edit, async () =>
            Saved(await _svc.SaveAssetAsync(id, d, Me), "Asset saved."));

        [HttpPut("assets/{id:int}/status")]
        public Task<IActionResult> AssetStatus(int id, [FromBody] InvAssetStatusDto d) => Run("assets", InvAction.Edit, async () =>
        {
            await _svc.SetAssetStatusAsync(id, d, Me);
            return Saved(id, "Asset marked " + d.Status + ".");
        });

        [HttpGet("transfers")]
        public Task<IActionResult> Transfers([FromQuery(Name = "")] InvListQuery q) => Run("transfers", InvAction.View, async () => Ok(await _svc.TransfersAsync(q)));

        [HttpPost("transfers")]
        public Task<IActionResult> AddTransfer([FromBody] InvTransferDto d) => Run("transfers", InvAction.Add, async () =>
        {
            int id = await _svc.AddTransferAsync(d, Me);
            return Saved(id, $"Transfer {InventoryService.No("TRF", id)} saved.");
        });

        [HttpGet("adjustments")]
        public Task<IActionResult> Adjustments([FromQuery(Name = "")] InvListQuery q) => Run("adjustments", InvAction.View, async () => Ok(await _svc.AdjustmentsAsync(q)));

        [HttpPost("adjustments")]
        public Task<IActionResult> AddAdjustment([FromBody] InvAdjustDto d) => Run("adjustments", InvAction.Add, async () =>
        {
            int id = await _svc.AddAdjustmentAsync(d, Me);
            return Saved(id, $"Adjustment {InventoryService.No("ADJ", id)} saved. Stock now matches the count.");
        });

        [HttpGet("lowstock")]
        public Task<IActionResult> LowStock([FromQuery(Name = "")] InvListQuery q) => Run("lowstock", InvAction.View, async () => Ok(await _svc.LowStockAsync(q)));

        // ------------------------------------------------------------------
        // Reports
        // ------------------------------------------------------------------
        [HttpGet("reports/{key}")]
        public Task<IActionResult> Report(string key, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? q,
            [FromQuery] int page = 1, [FromQuery] int size = 25) => Run("reports", InvAction.View, async () =>
        {
            var def = InventoryReports.Find(key);
            if (def == null) return Fail(404, "Report not found.");
            var r = await _reports.RunAsync(def, from, to, q, page, size);
            return base.Ok(new
            {
                success = true,
                title = def.Title,
                info = def.Info,
                hasDates = def.HasDates,
                columns = def.Cols.Select(c => new { field = c.Field, header = c.Header, kind = c.Kind, sum = c.Sum }),
                total = r.Total,
                page,
                size,
                rows = r.Rows,
                totals = r.Totals
            });
        });

        [HttpGet("reports/{key}/export")]
        public Task<IActionResult> Export(string key, [FromQuery] string format, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] string? q) =>
            Run("reports", InvAction.Export, async () =>
            {
                var def = InventoryReports.Find(key);
                if (def == null) return Fail(404, "Report not found.");
                var r = await _reports.RunAsync(def, from, to, q, 1, 0, all: true);
                string line = InventoryReports.FilterLine(from, to, q);
                string file = def.Title.Replace(" / ", "-").Replace(" ", "_") + "_" + InventoryService.TodayIst.ToString("dd-MM-yyyy");
                if ((format ?? "").Equals("pdf", StringComparison.OrdinalIgnoreCase))
                    return File(InventoryReports.ToPdf(r, line), "application/pdf", file + ".pdf");
                return File(InventoryReports.ToExcel(r, line), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file + ".xlsx");
            });
    }
}
