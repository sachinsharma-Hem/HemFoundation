using Dapper;
using HemFoundation.Data;
using HemFoundation.Services.SiteSettings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HemFoundation.Controllers.Api
{
    /// <summary>
    /// Admin → Site Settings: home page / contact settings, the 6 app videos, and school names.
    /// Admin login (session) only.
    /// </summary>
    [Route("api/site-settings")]
    [ApiController]
    public class SiteSettingsApiController : ControllerBase
    {
        private readonly SiteSettingsService _settings;
        private readonly ApplicationDbContext _context;
        private readonly ILogger<SiteSettingsApiController> _logger;

        public SiteSettingsApiController(SiteSettingsService settings, ApplicationDbContext context, ILogger<SiteSettingsApiController> logger)
        {
            _settings = settings;
            _context = context;
            _logger = logger;
        }

        private bool IsAdmin => HttpContext.Session.GetString("IsAdminLoggedIn") == "true";
        private IActionResult Fail(int status, string message) => StatusCode(status, new { success = false, message });

        private string AdminLabel()
        {
            var s = HttpContext.Session;
            return "admin:" + (s.GetString("AdminId") ?? s.GetString("UserId") ?? "?");
        }

        // ------------------------------------------------------------------
        // Home page & contact settings
        // ------------------------------------------------------------------

        [HttpGet]
        public async Task<IActionResult> Get()
        {
            if (!IsAdmin) return Fail(401, "Please log in with an admin account.");
            var v = await _settings.GetAsync(fresh: true);
            var fields = SiteSettingsService.Fields.Select(f => new
            {
                key = f.Key, group = f.Group, label = f.Label, kind = f.Kind, help = f.Help,
                defaultValue = f.Default,
                value = v.Saved(f.Key) ?? ""
            });
            return Ok(new { success = true, tableReady = v.TableReady, fields });
        }

        [HttpPut]
        public async Task<IActionResult> Save([FromBody] Dictionary<string, string?>? input)
        {
            if (!IsAdmin) return Fail(401, "Please log in with an admin account.");
            if (!Request.Headers.ContainsKey("X-Requested-With")) return Fail(400, "Invalid request.");
            if (input == null || input.Count == 0) return Fail(400, "Nothing to save.");

            var error = SiteSettingsService.Validate(input);
            if (error != null) return Fail(400, error);

            try
            {
                if (!await _settings.SaveAsync(input, AdminLabel()))
                    return Fail(409, "The site_settings table is not created yet. Please run the SQL script RunOnce_Update_2026_12_04.sql first.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Saving site settings failed");
                return Fail(500, "Could not save the settings. Please try again.");
            }
            return Ok(new { success = true, message = "Settings saved. The home page now shows the new values." });
        }

        // ------------------------------------------------------------------
        // School names (wj_institutes."Name")
        // ------------------------------------------------------------------

        [HttpGet("schools")]
        public async Task<IActionResult> Schools([FromQuery] string? q, [FromQuery] int page = 1)
        {
            if (!IsAdmin) return Fail(401, "Please log in with an admin account.");
            const int size = 20;
            page = Math.Max(1, page);
            string term = (q ?? "").Trim();

            var conn = _context.Database.GetDbConnection();
            const string where = @"
                FROM public.wj_institutes i
                LEFT JOIN public.users u ON u.userid = i.instituteid
                WHERE COALESCE(i.institutetype, '') ILIKE 'school%'
                  AND (@term = '' OR i.""Name"" ILIKE '%' || @term || '%'
                       OR i.instituteid::text = @term
                       OR COALESCE(u.mobileno, '') ILIKE '%' || @term || '%'
                       OR COALESCE(u.cityname, '') ILIKE '%' || @term || '%')";

            int total = await conn.ExecuteScalarAsync<int>("SELECT count(*) " + where, new { term });
            var rows = await conn.QueryAsync<SchoolRow>(@"
                SELECT i.instituteid AS Id, i.""Name"" AS Name, u.cityname AS City, u.mobileno AS Mobile,
                       (i.isactive::text = '1') AS Active " + where + @"
                ORDER BY i.""Name"" NULLS LAST, i.instituteid
                LIMIT @size OFFSET @skip",
                new { term, size, skip = (page - 1) * size });

            return Ok(new { success = true, total, page, pageSize = size, data = rows });
        }

        public class SchoolRow
        {
            public int Id { get; set; }
            public string? Name { get; set; }
            public string? City { get; set; }
            public string? Mobile { get; set; }
            public bool Active { get; set; }
        }

        public class SchoolNameDto
        {
            public string? Name { get; set; }
        }

        [HttpPut("schools/{id:int}")]
        public async Task<IActionResult> RenameSchool(int id, [FromBody] SchoolNameDto dto)
        {
            if (!IsAdmin) return Fail(401, "Please log in with an admin account.");
            if (!Request.Headers.ContainsKey("X-Requested-With")) return Fail(400, "Invalid request.");

            string name = System.Text.RegularExpressions.Regex.Replace((dto?.Name ?? "").Trim(), @"\s+", " ");
            if (name.Length < 3) return Fail(400, "Please enter the school name (at least 3 letters).");
            if (name.Length > 200) return Fail(400, "School name is too long (200 letters at most).");

            var conn = _context.Database.GetDbConnection();
            string? old = await conn.ExecuteScalarAsync<string?>(
                @"SELECT ""Name"" FROM public.wj_institutes WHERE instituteid = @id AND COALESCE(institutetype, '') ILIKE 'school%'", new { id });
            if (old == null && !await conn.ExecuteScalarAsync<bool>(
                    @"SELECT EXISTS (SELECT 1 FROM public.wj_institutes WHERE instituteid = @id AND COALESCE(institutetype, '') ILIKE 'school%')", new { id }))
                return Fail(404, "School not found.");

            if (string.Equals(old, name, StringComparison.Ordinal))
                return Ok(new { success = true, message = "No change.", name });

            await conn.ExecuteAsync(@"UPDATE public.wj_institutes SET ""Name"" = @name WHERE instituteid = @id", new { id, name });
            _logger.LogInformation("School {Id} renamed from {Old} to {New} by {Admin}", id, old, name, AdminLabel());
            return Ok(new { success = true, message = "School name updated.", name });
        }
    }
}
