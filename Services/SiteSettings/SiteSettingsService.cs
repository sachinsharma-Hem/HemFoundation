using Dapper;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;

namespace HemFoundation.Services.SiteSettings
{
    /// <summary>
    /// Home page and contact details that the admin can change from Admin → Site Settings.
    /// Values live in the optional table public.site_settings (Data/Scripts/RunOnce_Update_2026_12_04.sql).
    /// Every setting has a default (the text the site showed before), so the site looks the same
    /// when the table is missing or a value is left empty.
    /// </summary>
    public class SiteSettingsService
    {
        public record Field(string Key, string Group, string Label, string Kind, string Default, string? Help = null);

        public const string DefaultPlaylist = "https://www.youtube.com/playlist?list=PL_cukav0qxOe9anlQd2w8PFrPP9yDqth2";

        /// <summary>Every setting the admin page shows, in display order. Kind: text, textarea, url, email, phone.</summary>
        public static readonly IReadOnlyList<Field> Fields = new List<Field>
        {
            // Contact details (footer + "Contact Us" drawer)
            new("footer_address", "contact", "Office address (footer)", "textarea", "HEMA Foundation,PB Marg, Worli,\nMumbai - 400013", "Shown under CONTACT US in the footer of every page. Each new line starts a new line on the site."),
            new("contact_address", "contact", "Office address (Contact Us panel)", "textarea", "Ram Ratna House, Oasis Complex, Pandurang Budhkar Marg, Worli, Mumbai, Maharashtra 400013", "Full address shown when someone clicks Contact Us."),
            new("contact_phone", "contact", "Phone number", "phone", "+91 72280 01342", "Shown in the footer."),
            new("contact_whatsapp", "contact", "WhatsApp number", "phone", "917228001342", "With country code, digits only (for example 917228001342). Used for the WhatsApp buttons."),
            new("contact_email", "contact", "Email", "email", "admin@hemafoundation.org"),
            new("contact_map", "contact", "Map location (latitude,longitude)", "text", "19.004618822546863,72.82675180808754", "Open the office in Google Maps, right-click it and copy the two numbers."),
            new("website_url", "contact", "Website link (footer)", "url", "https://www.hemafoundation.org"),

            // Footer text and social links
            new("footer_about", "footer", "About text (footer)", "textarea", "HEMA Foundation is committed to building a value-based society by empowering educators and nurturing young minds."),
            new("social_playstore", "footer", "Google Play app link", "url", "https://play.google.com/store/apps/details?id=com.wHemVirtues_17809685&pcampaignid=web_share"),
            new("social_facebook", "footer", "Facebook link", "url", "https://www.facebook.com/hemafoundation"),
            new("social_instagram", "footer", "Instagram link", "url", "https://www.instagram.com/hema_foundation/?hl=en"),
            new("social_linkedin", "footer", "LinkedIn link", "url", "https://www.linkedin.com/in/hema-foundation-a921b51bb"),
            new("social_twitter", "footer", "X (Twitter) link", "url", "https://twitter.com/Hemafoundation"),
            new("social_youtube", "footer", "YouTube link", "url", "https://www.youtube.com/hemafoundation"),

            // HEM VIRTUES APP section on the home page (below "Our Partner Schools & Institutions")
            new("app_video_1", "videos", "Video 1 – Watch Films", "url", DefaultPlaylist),
            new("app_video_2", "videos", "Video 2 – Complete MCQs", "url", DefaultPlaylist),
            new("app_video_3", "videos", "Video 3 – Do PBL Activities", "url", DefaultPlaylist),
            new("app_video_4", "videos", "Video 4 – Earn Points", "url", DefaultPlaylist),
            new("app_video_5", "videos", "Video 5 – Get Badge", "url", DefaultPlaylist),
            new("app_video_6", "videos", "Video 6 – Grow Values", "url", DefaultPlaylist),
        };

        private static readonly Dictionary<string, Field> ByKey = Fields.ToDictionary(f => f.Key);
        private const string CacheKey = "site_settings:v1";

        private readonly string _cs;
        private readonly IMemoryCache _cache;
        private readonly ILogger<SiteSettingsService> _logger;

        public SiteSettingsService(IConfiguration config, IMemoryCache cache, ILogger<SiteSettingsService> logger)
        {
            _cs = config.GetConnectionString("DefaultConnection") ?? "";
            _cache = cache;
            _logger = logger;
        }

        /// <summary>The values the site should show: saved value, or the default when nothing is saved.</summary>
        public sealed class Values
        {
            private readonly Dictionary<string, string> _saved;
            internal Values(Dictionary<string, string> saved, bool tableReady) { _saved = saved; TableReady = tableReady; }

            /// <summary>False when public.site_settings does not exist yet (SQL script not run).</summary>
            public bool TableReady { get; }

            public string this[string key] => Get(key);

            public string Get(string key)
            {
                if (_saved.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v)) return v.Trim();
                return ByKey.TryGetValue(key, out var f) ? f.Default : "";
            }

            public string? Saved(string key) => _saved.TryGetValue(key, out var v) ? v : null;

            /// <summary>Digits only, for wa.me links.</summary>
            public string Digits(string key) => new string(Get(key).Where(char.IsDigit).ToArray());

            /// <summary>Lines of a multi-line value.</summary>
            public IEnumerable<string> Lines(string key) =>
                Get(key).Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

            /// <summary>A link that is safe to put in href: http(s) only, else the default.</summary>
            public string Url(string key)
            {
                var v = Get(key);
                return IsHttpUrl(v) ? v : (ByKey.TryGetValue(key, out var f) ? f.Default : "#");
            }

            /// <summary>Map "lat,lng" when it looks valid, else the default.</summary>
            public string Map()
            {
                var v = Get("contact_map").Replace(" ", "");
                return IsLatLng(v) ? v : ByKey["contact_map"].Default;
            }

            /// <summary>The website link without "https://" for display.</summary>
            public string WebsiteLabel()
            {
                var u = Url("website_url");
                return u.Replace("https://", "").Replace("http://", "").TrimEnd('/');
            }
        }

        public static bool IsHttpUrl(string? v) =>
            Uri.TryCreate(v?.Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp);

        public static bool IsLatLng(string? v)
        {
            var p = (v ?? "").Replace(" ", "").Split(',');
            return p.Length == 2
                && double.TryParse(p[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lat)
                && double.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lng)
                && lat is >= -90 and <= 90 && lng is >= -180 and <= 180;
        }

        /// <param name="fresh">true = read the database now (admin page), false = cached values (public pages).</param>
        public async Task<Values> GetAsync(bool fresh = false)
        {
            if (!fresh && _cache.TryGetValue(CacheKey, out Values? cached) && cached != null) return cached;

            var saved = new Dictionary<string, string>();
            bool ready = false;
            try
            {
                await using var c = new NpgsqlConnection(_cs);
                ready = await c.ExecuteScalarAsync<bool>("SELECT to_regclass('public.site_settings') IS NOT NULL");
                if (ready)
                {
                    var rows = await c.QueryAsync<(string key, string? value)>(
                        "SELECT setting_key, setting_value FROM public.site_settings");
                    foreach (var r in rows) saved[r.key] = r.value ?? "";
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Site settings could not be read; showing the default values.");
            }

            var values = new Values(saved, ready);
            _cache.Set(CacheKey, values, TimeSpan.FromMinutes(ready ? 10 : 2));
            return values;
        }

        /// <summary>Checks the values the admin sent. Returns an error message, or null when all are fine.</summary>
        public static string? Validate(IDictionary<string, string?> input)
        {
            foreach (var (key, raw) in input)
            {
                if (!ByKey.TryGetValue(key, out var f)) return $"Unknown setting \"{key}\".";
                var v = (raw ?? "").Trim();
                if (v.Length == 0) continue; // empty = use the default
                if (v.Length > 2000) return $"{f.Label} is too long.";
                switch (f.Kind)
                {
                    case "url" when !IsHttpUrl(v):
                        return $"{f.Label}: please enter a full link starting with https://";
                    case "email" when !System.Text.RegularExpressions.Regex.IsMatch(v, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"):
                        return $"{f.Label}: please enter a valid email address.";
                    case "phone" when !System.Text.RegularExpressions.Regex.IsMatch(v, @"^[0-9+\-\s()]{6,20}$"):
                        return $"{f.Label}: please enter a valid number.";
                }
                if (key == "contact_map" && !IsLatLng(v)) return "Map location: enter latitude,longitude (for example 19.0046,72.8267).";
            }
            return null;
        }

        /// <summary>Saves the given settings (insert or update). Returns false when the table does not exist.</summary>
        public async Task<bool> SaveAsync(IDictionary<string, string?> input, string updatedBy)
        {
            await using var c = new NpgsqlConnection(_cs);
            await c.OpenAsync();
            if (!await c.ExecuteScalarAsync<bool>("SELECT to_regclass('public.site_settings') IS NOT NULL")) return false;

            await using var tx = await c.BeginTransactionAsync();
            foreach (var (key, raw) in input)
            {
                await c.ExecuteAsync(@"
                    INSERT INTO public.site_settings (setting_key, setting_value, updated_at, updated_by)
                    VALUES (@key, @value, now(), @by)
                    ON CONFLICT (setting_key) DO UPDATE
                       SET setting_value = EXCLUDED.setting_value, updated_at = now(), updated_by = EXCLUDED.updated_by",
                    new { key, value = (raw ?? "").Trim(), by = updatedBy }, tx);
            }
            await tx.CommitAsync();
            _cache.Remove(CacheKey);
            return true;
        }
    }
}
