using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;

namespace HemFoundation.Services.SingleLogin
{
    /// <summary>
    /// One login at a time for each account. The login on a new device is stopped while another
    /// session is active, and the person can choose to close the previous session and log in here.
    /// The closed session is signed out on its next page or call.
    ///
    /// Table: public.user_login_sessions (PART 6 of Data/Scripts/RunOnce_Update_2026_11_27.sql).
    /// Until the table exists the check is skipped, so logins keep working as before.
    /// </summary>
    public class SingleLoginService
    {
        public const string SessionKeyName = "LoginKey";
        public const string SessionTokenName = "LoginToken";
        /// <summary>A session with no activity for this long is treated as closed (same as the server session).</summary>
        public static readonly TimeSpan IdleLimit = TimeSpan.FromHours(8);
        private static readonly TimeSpan CheckCache = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan TouchEvery = TimeSpan.FromMinutes(5);

        private readonly string _cs;
        private readonly IMemoryCache _cache;
        private readonly ILogger<SingleLoginService> _logger;
        private static bool? _tableExists;
        private static DateTime _tableCheckedAt;

        public SingleLoginService(IConfiguration config, IMemoryCache cache, ILogger<SingleLoginService> logger)
        {
            _cs = config.GetConnectionString("DefaultConnection") ?? "";
            _cache = cache;
            _logger = logger;
        }

        public record ActiveSession(string Token, string? Device, string? Ip, DateTime StartedAt, DateTime LastSeenAt);

        public static string AdminKey(long adminId) => "admin:" + adminId;
        public static string UserKey(string aspNetUserId) => "user:" + aspNetUserId;

        private async Task<bool> ReadyAsync(NpgsqlConnection c)
        {
            if (_tableExists == true) return true;
            if (_tableExists == false && DateTime.UtcNow - _tableCheckedAt < TimeSpan.FromMinutes(1)) return false;
            _tableExists = await c.ExecuteScalarAsync<bool>("SELECT to_regclass('public.user_login_sessions') IS NOT NULL");
            _tableCheckedAt = DateTime.UtcNow;
            if (_tableExists == false) _logger.LogWarning("Single login is off until Data/Scripts/RunOnce_Update_2026_11_27.sql (PART 6) is run.");
            return _tableExists == true;
        }

        /// <summary>The account's open session elsewhere, if any (closed or idle sessions do not count).</summary>
        public async Task<ActiveSession?> ActiveAsync(string key)
        {
            try
            {
                await using var c = new NpgsqlConnection(_cs);
                if (!await ReadyAsync(c)) return null;
                return await c.QueryFirstOrDefaultAsync<ActiveSession>(@"
                    SELECT session_token AS Token, device AS Device, ip AS Ip, started_at AS StartedAt, last_seen_at AS LastSeenAt
                    FROM public.user_login_sessions
                    WHERE user_key = @key AND last_seen_at > now() - @idle::interval",
                    new { key, idle = $"{(int)IdleLimit.TotalMinutes} minutes" });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Single login: could not read the active session");
                return null;
            }
        }

        /// <summary>Records this login as the account's only session. Returns the token to keep in the server session.</summary>
        public async Task<string> StartAsync(string key, HttpContext http)
        {
            string token = Guid.NewGuid().ToString("N");
            try
            {
                await using var c = new NpgsqlConnection(_cs);
                if (!await ReadyAsync(c)) return token;
                await c.ExecuteAsync(@"
                    INSERT INTO public.user_login_sessions (user_key, session_token, device, ip, started_at, last_seen_at)
                    VALUES (@key, @token, @device, @ip, now(), now())
                    ON CONFLICT (user_key) DO UPDATE SET session_token = EXCLUDED.session_token, device = EXCLUDED.device,
                        ip = EXCLUDED.ip, started_at = now(), last_seen_at = now()",
                    new { key, token, device = Device(http.Request.Headers.UserAgent.ToString()), ip = http.Connection.RemoteIpAddress?.ToString() });
                _cache.Set("sl:" + key, token, CheckCache);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Single login: could not save the session");
            }
            return token;
        }

        /// <summary>False when another login has replaced this session.</summary>
        public async Task<bool> IsCurrentAsync(string key, string token)
        {
            if (_cache.TryGetValue("sl:" + key, out string? cached) && cached != null) return cached == token;
            try
            {
                await using var c = new NpgsqlConnection(_cs);
                if (!await ReadyAsync(c)) return true;
                var row = await c.QueryFirstOrDefaultAsync<(string Token, DateTime LastSeenAt)>(
                    "SELECT session_token, last_seen_at FROM public.user_login_sessions WHERE user_key = @key", new { key });
                if (row.Token == null) return true;   // logged out elsewhere or never recorded: nothing to compare
                _cache.Set("sl:" + key, row.Token, CheckCache);
                if (row.Token != token) return false;

                // Keep the session marked active while it is used (not on every request).
                if (DateTime.UtcNow - DateTime.SpecifyKind(row.LastSeenAt, DateTimeKind.Utc) > TouchEvery)
                    await c.ExecuteAsync("UPDATE public.user_login_sessions SET last_seen_at = now() WHERE user_key = @key AND session_token = @token", new { key, token });
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Single login: check failed; letting the request through");
                return true;
            }
        }

        public async Task EndAsync(string? key, string? token)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(token)) return;
            _cache.Remove("sl:" + key);
            try
            {
                await using var c = new NpgsqlConnection(_cs);
                if (!await ReadyAsync(c)) return;
                await c.ExecuteAsync("DELETE FROM public.user_login_sessions WHERE user_key = @key AND session_token = @token", new { key, token });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Single login: could not end the session");
            }
        }

        /// <summary>"Chrome on Windows", "Safari on iPhone", ... from the browser's user agent.</summary>
        public static string Device(string ua)
        {
            if (string.IsNullOrWhiteSpace(ua)) return "Unknown device";
            string os = Regex.IsMatch(ua, "iPhone") ? "iPhone" : Regex.IsMatch(ua, "iPad") ? "iPad" : Regex.IsMatch(ua, "Android") ? "Android"
                : Regex.IsMatch(ua, "Windows") ? "Windows" : Regex.IsMatch(ua, "Mac OS X|Macintosh") ? "Mac" : Regex.IsMatch(ua, "Linux") ? "Linux" : "another device";
            string browser = Regex.IsMatch(ua, "Edg/") ? "Edge" : Regex.IsMatch(ua, "OPR/|Opera") ? "Opera" : Regex.IsMatch(ua, "SamsungBrowser") ? "Samsung Internet"
                : Regex.IsMatch(ua, "Firefox/") ? "Firefox" : Regex.IsMatch(ua, "Chrome/|CriOS/") ? "Chrome" : Regex.IsMatch(ua, "Safari/") ? "Safari" : "a browser";
            return $"{browser} on {os}";
        }
    }
}
