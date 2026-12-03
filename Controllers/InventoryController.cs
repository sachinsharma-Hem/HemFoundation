using HemFoundation.Services.Inventory;
using Microsoft.AspNetCore.Mvc;

namespace HemFoundation.Controllers
{
    /// <summary>Admin → Inventory Management pages. Each page needs the View right on its menu (Role &amp; Rights).</summary>
    [Route("Inventory")]
    public class InventoryController : Controller
    {
        public record PageInfo(string Key, string View, string Title, string Icon, string Subtitle);

        public static readonly IReadOnlyList<PageInfo> PageList = new List<PageInfo>
        {
            new("dashboard", "Dashboard", "Inventory Dashboard", "bi-speedometer2", "Stock, value, issues, returns and alerts at a glance."),
            new("items", "Items", "Item Master", "bi-box", "Add items with code, category, unit, image, opening stock and alert quantity."),
            new("purchases", "Purchases", "Stock Purchase", "bi-cart-plus", "What was bought, from whom, at what price – with the bill."),
            new("inward", "Inward", "Stock Inward", "bi-box-arrow-in-down", "Stock that arrived: how much, when, from which vendor and who received it."),
            new("issue", "Issue", "Stock Outward / Issue", "bi-box-arrow-up", "Give items to people. Available stock is shown and cannot be exceeded."),
            new("returns", "Returns", "Stock Return", "bi-arrow-counterclockwise", "Record full or partial returns – good, damaged or lost – with a photo."),
            new("pending", "Pending", "Pending Items", "bi-hourglass-split", "Who still has which items, and since when."),
            new("damage", "Damage", "Damaged / Lost Items", "bi-exclamation-octagon", "Separate record of damaged, missing and lost stock."),
            new("assets", "Assets", "Asset Tracking", "bi-laptop", "Laptops, tablets, mobiles, printers… one by one with serial number and history."),
            new("transfers", "Transfers", "Stock Transfer", "bi-arrow-left-right", "Move stock between stores, departments and branches."),
            new("adjustments", "Adjustments", "Stock Adjustment", "bi-sliders2", "Correct the system stock to match the physical count."),
            new("lowstock", "LowStock", "Low Stock Alerts", "bi-bell", "Items at or below their alert quantity, and out of stock items."),
            new("reports", "Reports", "Inventory Reports", "bi-file-earmark-bar-graph", "15 reports with date filter, search, Excel / PDF export and print."),
            new("masters", "Masters", "Vendors & Locations", "bi-shop", "Vendors, stores / departments / branches and item categories."),
        };

        private readonly InventoryAccess _access;
        private readonly InventoryReports _reports;

        public InventoryController(InventoryAccess access, InventoryReports reports)
        {
            _access = access;
            _reports = reports;
        }

        [HttpGet("")]
        [HttpGet("{page}")]
        public async Task<IActionResult> Page(string? page)
        {
            if (!InventoryAccess.IsAdmin(HttpContext)) return RedirectToAction("Index", "Home");
            var info = PageList.FirstOrDefault(p => p.View.Equals(page ?? "Dashboard", StringComparison.OrdinalIgnoreCase)
                                                    || p.Key.Equals(page ?? "dashboard", StringComparison.OrdinalIgnoreCase));
            if (info == null) return NotFound();

            var rights = await _access.RightsAsync(HttpContext);
            if (page == null && !rights["dashboard"].View)
            {
                // no dashboard right: open the first page they may see
                var first = PageList.FirstOrDefault(p => rights[p.Key].View);
                if (first != null) return Redirect("/Inventory/" + first.View);
            }
            ViewData["Title"] = info.Title;
            ViewData["InvPage"] = info;
            ViewData["InvAllowed"] = rights[info.Key].View;
            return View(rights[info.Key].View ? info.View : "NoAccess");
        }

        /// <summary>Printable report (all rows), opens the print dialog.</summary>
        [HttpGet("Print/{key}")]
        public async Task<IActionResult> Print(string key, DateTime? from, DateTime? to, string? q)
        {
            if (!InventoryAccess.IsAdmin(HttpContext)) return RedirectToAction("Index", "Home");
            if (!await _access.CanAsync(HttpContext, "reports", InvAction.Print)) return Content("You do not have the print right for inventory reports.");
            var def = InventoryReports.Find(key);
            if (def == null) return NotFound();
            var r = await _reports.RunAsync(def, from, to, q, 1, 0, all: true);
            ViewData["Filter"] = InventoryReports.FilterLine(from, to, q);
            return View("Print", r);
        }
    }
}
