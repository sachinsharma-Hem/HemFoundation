using Dapper;
using HemFoundation.Services.Notifications;
using Npgsql;

namespace HemFoundation.Services.HemSampark
{
    /// <summary>
    /// "Read first" records and the daily feedback of HEM Sampark
    /// (tables: Data/Scripts/RunOnce_HemSampark_ReadFeedback_2026_12_19.sql).
    /// When the tables are not there yet, everything here reports "not enabled"
    /// and HEM Sampark behaves as before (quiz not locked, no feedback box).
    /// </summary>
    public class HemSamparkEngagement
    {
        private readonly string _cs;
        private readonly ILogger<HemSamparkEngagement> _logger;
        private static bool? _ready;          // cached once the tables exist
        private static DateTime _checkedAt;

        public HemSamparkEngagement(IConfiguration config, ILogger<HemSamparkEngagement> logger)
        {
            _cs = config.GetConnectionString("DefaultConnection") ?? "";
            _logger = logger;
        }

        private NpgsqlConnection Open() => new(_cs);

        /// <summary>True when both tables exist (checked again every 5 minutes until they do).</summary>
        public async Task<bool> ReadyAsync()
        {
            if (_ready == true) return true;
            if (_ready == false && DateTime.UtcNow - _checkedAt < TimeSpan.FromMinutes(5)) return false;
            try
            {
                await using var db = Open();
                _ready = await db.ExecuteScalarAsync<bool>(
                    "SELECT to_regclass('public.hemsampark_read') IS NOT NULL AND to_regclass('public.hemsampark_feedback') IS NOT NULL");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "HEM Sampark: could not check the read/feedback tables");
                _ready = false;
            }
            _checkedAt = DateTime.UtcNow;
            return _ready == true;
        }

        // ------------------------------------------------------------------
        // Learn stage
        // ------------------------------------------------------------------
        public async Task<DateTime?> ReadAtAsync(string userKey, int entryId)
        {
            await using var db = Open();
            return await db.ExecuteScalarAsync<DateTime?>(
                "SELECT read_at FROM hemsampark_read WHERE daily_entry_id = @entryId AND user_id = @userKey",
                new { entryId, userKey });
        }

        public async Task<DateTime> MarkReadAsync(string userKey, int entryId, DateTime now)
        {
            await using var db = Open();
            await db.ExecuteAsync(@"
                INSERT INTO hemsampark_read (user_id, daily_entry_id, read_at) VALUES (@userKey, @entryId, @now)
                ON CONFLICT (daily_entry_id, user_id) DO NOTHING", new { userKey, entryId, now });
            return await db.ExecuteScalarAsync<DateTime>(
                "SELECT read_at FROM hemsampark_read WHERE daily_entry_id = @entryId AND user_id = @userKey",
                new { entryId, userKey });
        }

        /// <summary>Publications this user read (for the dashboard figures).</summary>
        public async Task<int> ReadCountAsync(string userKey)
        {
            await using var db = Open();
            return await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM hemsampark_read WHERE user_id = @userKey", new { userKey });
        }

        // ------------------------------------------------------------------
        // Daily feedback
        // ------------------------------------------------------------------
        public class Feedback
        {
            public long Id { get; set; }
            public string UserKey { get; set; } = "";
            public int DailyEntryId { get; set; }
            public int Rating { get; set; }
            public string? Learned { get; set; }
            public string? WillPractise { get; set; }
            public DateTime CreatedAt { get; set; }
            public DateTime? UpdatedAt { get; set; }
        }

        private const string FeedbackColumns =
            "id, user_id AS UserKey, daily_entry_id AS DailyEntryId, rating, learned, will_practise AS WillPractise, created_at AS CreatedAt, updated_at AS UpdatedAt";

        public async Task<Feedback?> GetFeedbackAsync(string userKey, int entryId)
        {
            await using var db = Open();
            return await db.QueryFirstOrDefaultAsync<Feedback>(
                $"SELECT {FeedbackColumns} FROM hemsampark_feedback WHERE daily_entry_id = @entryId AND user_id = @userKey",
                new { entryId, userKey });
        }

        public async Task<Feedback> SaveFeedbackAsync(string userKey, int entryId, int rating, string? learned, string? willPractise, DateTime now)
        {
            await using var db = Open();
            await db.ExecuteAsync(@"
                INSERT INTO hemsampark_feedback (user_id, daily_entry_id, rating, learned, will_practise, created_at)
                VALUES (@userKey, @entryId, @rating, @learned, @willPractise, @now)
                ON CONFLICT (daily_entry_id, user_id) DO UPDATE
                SET rating = EXCLUDED.rating, learned = EXCLUDED.learned,
                    will_practise = EXCLUDED.will_practise, updated_at = @now",
                new { userKey, entryId, rating, learned, willPractise, now });
            return (await GetFeedbackAsync(userKey, entryId))!;
        }

        public class FeedbackSummary
        {
            public int Count { get; set; }
            public double Average { get; set; }
            public int R1 { get; set; }
            public int R2 { get; set; }
            public int R3 { get; set; }
            public int R4 { get; set; }
            public int R5 { get; set; }
        }

        public async Task<(List<Feedback> Items, int Total, FeedbackSummary Summary)> ListFeedbackAsync(
            int? entryId, DateTime? from, DateTime? to, int? rating, string? search, List<string>? userKeys, int page, int pageSize)
        {
            var where = new List<string> { "1 = 1" };
            if (entryId is > 0) where.Add("f.daily_entry_id = @entryId");
            if (from != null) where.Add("f.created_at >= @from");
            if (to != null) where.Add("f.created_at < @to");
            if (rating is >= 1 and <= 5) where.Add("f.rating = @rating");
            if (!string.IsNullOrWhiteSpace(search))
                where.Add("(f.learned ILIKE @like OR f.will_practise ILIKE @like" + (userKeys is { Count: > 0 } ? " OR f.user_id = ANY(@userKeys)" : "") + ")");
            string w = string.Join(" AND ", where);
            var p = new
            {
                entryId, from, to = to?.AddDays(1), rating,
                like = "%" + (search ?? "").Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%",
                userKeys = (userKeys ?? new List<string>()).ToArray(),
                offset = (page - 1) * pageSize, pageSize
            };

            await using var db = Open();
            var summary = await db.QueryFirstAsync<FeedbackSummary>($@"
                SELECT count(*)::int AS Count, coalesce(round(avg(rating)::numeric, 2), 0)::float8 AS Average,
                       count(*) FILTER (WHERE rating = 1)::int AS R1, count(*) FILTER (WHERE rating = 2)::int AS R2,
                       count(*) FILTER (WHERE rating = 3)::int AS R3, count(*) FILTER (WHERE rating = 4)::int AS R4,
                       count(*) FILTER (WHERE rating = 5)::int AS R5
                FROM hemsampark_feedback f WHERE {w}", p);
            var items = (await db.QueryAsync<Feedback>(
                $"SELECT {FeedbackColumns.Replace("id,", "f.id,")} FROM hemsampark_feedback f WHERE {w} ORDER BY f.created_at DESC, f.id DESC OFFSET @offset LIMIT @pageSize", p)).ToList();
            return (items, summary.Count, summary);
        }

        /// <summary>Reads and feedback of one publication, for the admin dashboard.</summary>
        public async Task<(int Reads, int Feedback, double Average)> EntryFiguresAsync(int entryId)
        {
            await using var db = Open();
            var r = await db.QueryFirstAsync<(int, int, double)>(@"
                SELECT (SELECT count(*)::int FROM hemsampark_read WHERE daily_entry_id = @entryId),
                       (SELECT count(*)::int FROM hemsampark_feedback WHERE daily_entry_id = @entryId),
                       (SELECT coalesce(round(avg(rating)::numeric, 2), 0)::float8 FROM hemsampark_feedback WHERE daily_entry_id = @entryId)",
                new { entryId });
            return r;
        }
    }

    /// <summary>
    /// Automatic HEM Sampark notifications (in-app bell, through NotificationService):
    ///  - "Today's HEM Sampark is live" once today's publication is published and the
    ///    morning hour has come (HemSampark:NotifyHour, default 7);
    ///  - an evening reminder to those who have not taken today's quiz yet
    ///    (HemSampark:ReminderHour, default 18).
    /// Recipients: HEM Sampark participants (took a quiz in the last 60 days) plus the
    /// roles in HemSampark:NotifyRoles. Each event is sent once (event key).
    /// Switch off with HemSampark:AutoNotify = false.
    /// </summary>
    public class HemSamparkNotifyWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly IConfiguration _config;
        private readonly ILogger<HemSamparkNotifyWorker> _logger;

        public HemSamparkNotifyWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<HemSamparkNotifyWorker> logger)
        {
            _scopes = scopes; _config = config; _logger = logger;
        }

        public const int ParticipantDays = 60;

        public static List<NotificationTarget> Audience(IConfiguration config, bool pendingOnly, int entryId)
        {
            var list = new List<NotificationTarget>
            {
                pendingOnly
                    ? new NotificationTarget { Type = "hemsampark_pending", Value = entryId.ToString(), Label = "HEM Sampark participants who have not taken today's quiz" }
                    : new NotificationTarget { Type = "hemsampark", Value = ParticipantDays.ToString(), Label = "HEM Sampark participants" }
            };
            if (!pendingOnly)
                foreach (var role in config.GetSection("HemSampark:NotifyRoles").Get<string[]>() ?? Array.Empty<string>())
                    if (!string.IsNullOrWhiteSpace(role)) list.Add(NotificationTarget.Role(role.Trim()));
            return list;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(40), stoppingToken).ContinueWith(_ => { });
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (_config.GetValue<bool?>("HemSampark:AutoNotify") ?? true) await TickAsync();
                }
                catch (Exception ex) { _logger.LogDebug(ex, "HEM Sampark notify check skipped"); }
                await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken).ContinueWith(_ => { });
            }
        }

        private async Task TickAsync()
        {
            using var scope = _scopes.CreateScope();
            var clock = scope.ServiceProvider.GetRequiredService<HemSamparkClock>();
            var notifications = scope.ServiceProvider.GetRequiredService<NotificationService>();
            if (!await notifications.ReadyAsync()) return;

            var now = clock.Now;
            int liveHour = Math.Clamp(_config.GetValue<int?>("HemSampark:NotifyHour") ?? 7, 0, 23);
            int reminderHour = Math.Clamp(_config.GetValue<int?>("HemSampark:ReminderHour") ?? 18, 0, 23);
            if (now.Hour < liveHour) return;

            await using var db = new NpgsqlConnection(_config.GetConnectionString("DefaultConnection"));
            var entry = await db.QueryFirstOrDefaultAsync<(int Id, string? Title, string? Heading)>(@"
                SELECT id, title, celebrationheadingen FROM dailysamparkentries
                WHERE status = 'Published' AND publishedpdfurl IS NOT NULL
                  AND entrydate >= @day AND entrydate < @next
                ORDER BY publishedat DESC LIMIT 1", new { day = now.Date, next = now.Date.AddDays(1) });
            if (entry.Id == 0) return;
            string title = !string.IsNullOrWhiteSpace(entry.Title) ? entry.Title!.Trim() : (entry.Heading ?? "HEM Sampark").Trim();

            await notifications.TryPublishAsync(new NotificationRequest
            {
                Title = "Today's HEM Sampark is live 🌅",
                Message = $"\"{title}\" – read today's publication, then take the quiz and keep your value streak going.",
                Link = "/hem-sampark/dashboard",
                Category = "hemsampark",
                EventKey = $"hemsampark_live_{entry.Id}",
                Targets = Audience(_config, false, entry.Id)
            });

            if (now.Hour >= reminderHour)
                await notifications.TryPublishAsync(new NotificationRequest
                {
                    Title = "Your HEM Sampark quiz is waiting ⏳",
                    Message = $"You have not taken today's quiz on \"{title}\" yet. It takes only a few minutes – don't break your streak!",
                    Link = "/hem-sampark/dashboard",
                    Category = "hemsampark",
                    EventKey = $"hemsampark_reminder_{entry.Id}",
                    Targets = Audience(_config, true, entry.Id)
                });
        }
    }
}
