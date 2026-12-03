using Dapper;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;

namespace HemFoundation.Services.Inventory
{
    /// <summary>The rights one admin has on one inventory page (from Menus + RoleMenuRights).</summary>
    public class InvRight
    {
        public bool View { get; set; }
        public bool Add { get; set; }
        public bool Edit { get; set; }
        public bool Delete { get; set; }
        public bool Export { get; set; }
        public bool Print { get; set; }

        public static InvRight All => new() { View = true, Add = true, Edit = true, Delete = true, Export = true, Print = true };
    }

    public enum InvAction { View, Add, Edit, Delete, Export, Print }

    /// <summary>
    /// Who is using the inventory pages and what they may do there.
    /// Uses the existing Role &amp; Rights system: a super admin may do everything; any other admin gets
    /// the rights stored in RoleMenuRights for their role on each "/Inventory/..." menu.
    /// </summary>
    public class InventoryAccess
    {
        /// <summary>Page key → menu address (RouteUrl) of the sub-menu that controls it.</summary>
        public static readonly IReadOnlyDictionary<string, string> Pages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["dashboard"] = "/inventory/dashboard",
            ["items"] = "/inventory/items",
            ["purchases"] = "/inventory/purchases",
            ["inward"] = "/inventory/inward",
            ["issue"] = "/inventory/issue",
            ["returns"] = "/inventory/returns",
            ["pending"] = "/inventory/pending",
            ["damage"] = "/inventory/damage",
            ["assets"] = "/inventory/assets",
            ["transfers"] = "/inventory/transfers",
            ["adjustments"] = "/inventory/adjustments",
            ["lowstock"] = "/inventory/lowstock",
            ["reports"] = "/inventory/reports",
            ["masters"] = "/inventory/masters",
        };

        private readonly string _cs;
        private readonly IMemoryCache _cache;

        public InventoryAccess(IConfiguration config, IMemoryCache cache)
        {
            _cs = config.GetConnectionString("DefaultConnection") ?? "";
            _cache = cache;
        }

        public static bool IsAdmin(HttpContext http) => http.Session.GetString("IsAdminLoggedIn") == "true";

        public static string UserName(HttpContext http)
        {
            var s = http.Session;
            var name = s.GetString("UserFullName");
            if (string.IsNullOrWhiteSpace(name)) name = s.GetString("UserEmail");
            if (string.IsNullOrWhiteSpace(name)) name = "Admin " + (s.GetString("AdminId") ?? "");
            return name!.Trim();
        }

        /// <summary>Rights on every inventory page for the logged-in admin (empty when not an admin).</summary>
        public async Task<Dictionary<string, InvRight>> RightsAsync(HttpContext http)
        {
            var result = Pages.Keys.ToDictionary(k => k, _ => new InvRight(), StringComparer.OrdinalIgnoreCase);
            if (!IsAdmin(http)) return result;

            if (http.Session.GetString("IsSuperAdmin") == "true")
            {
                foreach (var k in Pages.Keys) result[k] = InvRight.All;
                return result;
            }

            string role = http.Session.GetString("UserRole") ?? "Admin";
            var byUrl = await _cache.GetOrCreateAsync("inv-rights:" + role, async e =>
            {
                e.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60);
                await using var c = new NpgsqlConnection(_cs);
                var rows = await c.QueryAsync<(string url, bool v, bool a, bool ed, bool d, bool ex, bool p)>(@"
                    SELECT lower(m.""RouteUrl""), bool_or(r.""CanView""), bool_or(r.""CanAdd""), bool_or(r.""CanEdit""),
                           bool_or(r.""CanDelete""), bool_or(r.""CanExport""), bool_or(r.""CanPrint"")
                    FROM public.""RoleMenuRights"" r
                    JOIN public.aspnetroles ro ON ro.id = r.""RoleId""
                    JOIN public.""Menus"" m ON m.""Id"" = r.""MenuId""
                    WHERE ro.""Name"" = @role AND r.""IsActive"" AND NOT r.""IsDeleted"" AND m.""IsActive"" AND NOT m.""IsDeleted""
                      AND lower(m.""RouteUrl"") LIKE '/inventory/%'
                    GROUP BY lower(m.""RouteUrl"")", new { role });
                return rows.ToDictionary(r => r.url, r => new InvRight { View = r.v, Add = r.a, Edit = r.ed, Delete = r.d, Export = r.ex, Print = r.p });
            }) ?? new();

            foreach (var (key, url) in Pages)
                if (byUrl.TryGetValue(url, out var r) && r.View) result[key] = r;
            return result;
        }

        public async Task<bool> CanAsync(HttpContext http, string page, InvAction action)
        {
            var all = await RightsAsync(http);
            if (!all.TryGetValue(page, out var r)) return false;
            return action switch
            {
                InvAction.View => r.View,
                InvAction.Add => r.View && r.Add,
                InvAction.Edit => r.View && r.Edit,
                InvAction.Delete => r.View && r.Delete,
                InvAction.Export => r.View && r.Export,
                InvAction.Print => r.View && r.Print,
                _ => false
            };
        }
    }

    /// <summary>A mistake in what the user entered; the message is shown to them as it is.</summary>
    public class InvError : Exception
    {
        public InvError(string message) : base(message) { }
    }

    /// <summary>Saves bills and photos under wwwroot/uploads/inventory/…</summary>
    public class InventoryFiles
    {
        private static readonly Dictionary<string, byte[][]> Magic = new()
        {
            [".jpg"] = new[] { new byte[] { 0xFF, 0xD8, 0xFF } },
            [".jpeg"] = new[] { new byte[] { 0xFF, 0xD8, 0xFF } },
            [".png"] = new[] { new byte[] { 0x89, 0x50, 0x4E, 0x47 } },
            [".webp"] = new[] { new byte[] { 0x52, 0x49, 0x46, 0x46 } },
            [".pdf"] = new[] { new byte[] { 0x25, 0x50, 0x44, 0x46 } },
        };

        private readonly IWebHostEnvironment _env;
        public InventoryFiles(IWebHostEnvironment env) { _env = env; }

        /// <summary>Saves the file and returns its web address, or null when no file was sent.</summary>
        public async Task<string?> SaveAsync(IFormFile? file, string folder, bool allowPdf)
        {
            if (file == null || file.Length == 0) return null;
            string ext = Path.GetExtension(file.FileName ?? "").ToLowerInvariant();
            bool allowed = ext is ".jpg" or ".jpeg" or ".png" or ".webp" || (allowPdf && ext == ".pdf");
            if (!allowed) throw new InvError(allowPdf ? "Please upload a PDF, JPG or PNG file." : "Please upload a JPG or PNG photo.");
            if (file.Length > 10 * 1024 * 1024) throw new InvError("File is too large (10 MB at most).");

            var head = new byte[8];
            await using (var s = file.OpenReadStream())
            {
                int n = await s.ReadAsync(head.AsMemory(0, head.Length));
                if (n < 4 || !Magic[ext].Any(m => head.Take(m.Length).SequenceEqual(m)))
                    throw new InvError("The file does not look like a real " + ext.TrimStart('.').ToUpperInvariant() + " file.");
            }

            string month = DateTime.UtcNow.AddMinutes(330).ToString("yyyyMM");
            string dir = Path.Combine(_env.WebRootPath, "uploads", "inventory", folder, month);
            Directory.CreateDirectory(dir);
            string name = Guid.NewGuid().ToString("N") + ext;
            await using (var fs = new FileStream(Path.Combine(dir, name), FileMode.CreateNew))
                await file.CopyToAsync(fs);
            return $"/uploads/inventory/{folder}/{month}/{name}";
        }
    }
}
