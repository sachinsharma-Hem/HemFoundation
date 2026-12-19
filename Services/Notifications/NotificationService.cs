using System.Threading.Channels;
using Dapper;
using Npgsql;

namespace HemFoundation.Services.Notifications
{
    /// <summary>Who is looking at the bell: an admin-panel account ("Admins"."Id") or a portal user (users.userid).</summary>
    public readonly record struct NotificationViewer(string Kind, long Id)
    {
        public const string Admin = "admin";
        public const string User = "user";
        public bool IsValid => Id > 0 && (Kind == Admin || Kind == User);
        public bool IsAdmin => Kind == Admin;

        public static NotificationViewer From(HttpContext http)
        {
            var s = http.Session;
            if (s.GetString("IsAdminLoggedIn") != "true") return default;
            if (long.TryParse(s.GetString("AdminId"), out long adminId) && adminId > 0) return new(Admin, adminId);
            int userId = s.GetInt32("UserID") ?? 0;
            return userId > 0 ? new(User, userId) : default;
        }
    }

    /// <summary>One choice of the sender: a role, a school, a student, a portal user or an admin account.</summary>
    public class NotificationTarget
    {
        public string Type { get; set; } = "";        // role, institute, student, user, admin
        public string Value { get; set; } = "";
        public string? Audience { get; set; }         // institute: all, students, teachers, school
        public string? Label { get; set; }

        public static NotificationTarget Role(string role) => new() { Type = "role", Value = role, Label = role };
        public static NotificationTarget Student(long id, string? name = null) => new() { Type = "student", Value = id.ToString(), Label = name };
        public static NotificationTarget User(long id, string? name = null) => new() { Type = "user", Value = id.ToString(), Label = name };
    }

    public class NotificationRequest
    {
        public string Title { get; set; } = "";
        public string Message { get; set; } = "";
        public string? Link { get; set; }
        public string Category { get; set; } = "manual";
        public List<NotificationTarget> Targets { get; set; } = new();
        /// <summary>Set for automatic notifications: the same key is sent only once (retries do nothing).</summary>
        public string? EventKey { get; set; }
        public string CreatedByKind { get; set; } = "system";
        public long? CreatedById { get; set; }
        public string? CreatedByName { get; set; }
    }

    /// <summary>Notifications waiting to be delivered (filled by NotificationService, emptied by NotificationWorker).</summary>
    public class NotificationQueue
    {
        private readonly Channel<long> _channel = Channel.CreateUnbounded<long>(new UnboundedChannelOptions { SingleReader = true });
        public void Enqueue(long id) => _channel.Writer.TryWrite(id);
        public ChannelReader<long> Reader => _channel.Reader;
    }

    /// <summary>
    /// Central notification module. Every feature sends through PublishAsync / TryPublishAsync; recipients are
    /// worked out in the background (one INSERT … SELECT per target) so a big role or school never slows the request.
    /// Tables: Data/Scripts/RunOnce_Notifications_2026_12_04.sql.
    /// </summary>
    public class NotificationService
    {
        private readonly string _cs;
        private readonly NotificationQueue _queue;
        private readonly ILogger<NotificationService> _logger;
        private static volatile bool _ready;            // tables exist (checked once, then remembered)
        private static bool? _adminRoleColumn;          // "Admins"."RoleName" exists?

        public static readonly string[] Categories = { "manual", "mcq_assigned", "mcq_submitted", "affiliate_bill", "affiliate_expense", "bulk_upload", "hemsampark" };
        public static readonly string[] TargetTypes = { "role", "institute", "student", "user", "admin", "hemsampark", "hemsampark_pending" };
        public static readonly string[] Audiences = { "all", "students", "teachers", "school" };

        public NotificationService(IConfiguration configuration, NotificationQueue queue, ILogger<NotificationService> logger)
        {
            _cs = configuration.GetConnectionString("DefaultConnection") ?? "";
            _queue = queue;
            _logger = logger;
        }

        private NpgsqlConnection Open() => new(_cs);

        public class NotificationException : Exception { public NotificationException(string m) : base(m) { } }

        public static DateTime NowIst()
        {
            try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")); }
            catch { return DateTime.UtcNow.AddMinutes(330); }
        }

        public async Task<bool> ReadyAsync()
        {
            if (_ready) return true;
            await using var db = Open();
            _ready = await db.ExecuteScalarAsync<bool>(
                "SELECT to_regclass('public.hf_notification') IS NOT NULL AND to_regclass('public.hf_notification_recipient') IS NOT NULL AND to_regclass('public.hf_notification_target') IS NOT NULL");
            return _ready;
        }

        /// <summary>Only site paths ("/x") or https links are allowed as click targets.</summary>
        public static string? CleanLink(string? link)
        {
            if (string.IsNullOrWhiteSpace(link)) return null;
            string l = link.Trim();
            if (l.Length > 500) throw new NotificationException("The link is too long.");
            if (l.StartsWith("/") && !l.StartsWith("//") && !l.Contains('\\')) return l;
            if (Uri.TryCreate(l, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps) return u.ToString();
            throw new NotificationException("The link must be a page of this site (starting with /) or an https:// address.");
        }

        // =====================================================================
        // Sending
        // =====================================================================
        /// <summary>Saves the notification and queues delivery. Returns null when EventKey was already sent.</summary>
        public async Task<long?> PublishAsync(NotificationRequest r)
        {
            string title = (r.Title ?? "").Trim(), message = (r.Message ?? "").Trim();
            if (title.Length == 0) throw new NotificationException("Please enter a title.");
            if (title.Length > 200) throw new NotificationException("The title is too long (200 characters at most).");
            if (message.Length == 0) throw new NotificationException("Please enter a message.");
            if (message.Length > 4000) throw new NotificationException("The message is too long (4000 characters at most).");
            if (!Categories.Contains(r.Category)) throw new NotificationException("Unknown notification type.");
            var targets = (r.Targets ?? new()).Where(t => t != null && !string.IsNullOrWhiteSpace(t.Value))
                .GroupBy(t => (t.Type, t.Value.Trim(), t.Audience)).Select(g => g.First()).ToList();
            if (targets.Count == 0) throw new NotificationException("Please choose who gets this notification.");
            if (targets.Count > 5000) throw new NotificationException("Too many recipients picked at once.");
            foreach (var t in targets)
            {
                if (!TargetTypes.Contains(t.Type)) throw new NotificationException("Unknown target type.");
                if (t.Type != "role" && !long.TryParse(t.Value, out _)) throw new NotificationException("A picked recipient is not valid.");
                if (t.Type == "institute" && !Audiences.Contains(t.Audience ?? "all")) throw new NotificationException("Unknown audience.");
            }
            if (!await ReadyAsync()) return null;
            string? link = CleanLink(r.Link);

            string typeOf = targets.Select(t => t.Type == "admin" ? "user" : t.Type).Distinct().Count() == 1
                ? (targets[0].Type == "admin" ? "user" : targets[0].Type) : "user";
            string summary = Summary(targets);

            await using var db = Open();
            await db.OpenAsync();
            await using var tx = await db.BeginTransactionAsync();
            long? id = await db.ExecuteScalarAsync<long?>(@"
                INSERT INTO hf_notification (title, message, link, category, target_type, target_summary, event_key,
                                             created_by_kind, created_by_id, created_by_name, status, created_date)
                VALUES (@title, @message, @link, @Category, @typeOf, @summary, @EventKey,
                        @CreatedByKind, @CreatedById, @CreatedByName, 'queued', @now)
                ON CONFLICT (event_key) WHERE event_key IS NOT NULL DO NOTHING
                RETURNING id",
                new { title, message, link, r.Category, typeOf, summary, r.EventKey, r.CreatedByKind, r.CreatedById, r.CreatedByName, now = NowIst() }, tx);
            if (id == null) { await tx.RollbackAsync(); return null; }   // already sent for this event
            foreach (var t in targets)
                await db.ExecuteAsync(@"INSERT INTO hf_notification_target (notification_id, target_type, target_value, audience, target_label)
                                        VALUES (@id, @Type, @Value, @aud, @Label)",
                    new { id, t.Type, Value = t.Value.Trim(), aud = t.Type == "institute" ? (t.Audience ?? "all") : null, Label = Trim(t.Label, 300) }, tx);
            await tx.CommitAsync();
            _queue.Enqueue(id.Value);
            return id;
        }

        /// <summary>For automatic notifications: never throws, so the business action that already succeeded is not affected.</summary>
        public async Task<long?> TryPublishAsync(NotificationRequest r)
        {
            try { return await PublishAsync(r); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Notification '{Category}' ({Key}) was not sent", r.Category, r.EventKey);
                return null;
            }
        }

        private static string? Trim(string? s, int max) => string.IsNullOrEmpty(s) ? s : (s.Length > max ? s[..max] : s);

        private static string Summary(List<NotificationTarget> t)
        {
            string Name(string type) => type switch { "role" => "role", "institute" => "school", "student" => "student", "admin" => "admin", "hemsampark" or "hemsampark_pending" => "HEM Sampark group", _ => "user" };
            if (t.Count == 1)
            {
                var x = t[0];
                string who = string.IsNullOrWhiteSpace(x.Label) ? x.Value : x.Label!;
                string aud = x.Type == "institute" && (x.Audience ?? "all") != "all" ? $" ({x.Audience})" : "";
                return Trim($"{char.ToUpper(Name(x.Type)[0])}{Name(x.Type)[1..]}: {who}{aud}", 500)!;
            }
            return Trim(string.Join(", ", t.GroupBy(x => x.Type).Select(g => $"{g.Count()} {Name(g.Key)}{(g.Count() > 1 ? "s" : "")}")), 500)!;
        }

        /// <summary>Works out the recipients of a queued notification (called by the worker).</summary>
        public async Task DeliverAsync(long id, CancellationToken ct = default)
        {
            await using var db = Open();
            await db.OpenAsync(ct);
            var targets = (await db.QueryAsync<NotificationTarget>(
                "SELECT target_type AS Type, target_value AS Value, audience AS Audience FROM hf_notification_target WHERE notification_id = @id", new { id })).ToList();
            bool roleColumn = await AdminRoleColumnAsync(db);
            var now = NowIst();
            try
            {
                foreach (var t in targets)
                {
                    long.TryParse(t.Value, out long n);
                    var p = new { id, v = t.Value, n, now };
                    switch (t.Type)
                    {
                        case "role":
                            await db.ExecuteAsync(@"
                                INSERT INTO hf_notification_recipient (notification_id, recipient_kind, recipient_id, delivered_date)
                                SELECT DISTINCT @id, 'user', u.userid, @now
                                FROM users u
                                JOIN aspnetuserroles ur ON ur.userid = u.aspnetuserid
                                JOIN aspnetroles r ON r.id = ur.roleid AND r.""Name"" = @v
                                WHERE coalesce(u.isactive::text, '1') NOT IN ('0', 'false')
                                ON CONFLICT DO NOTHING", p, commandTimeout: 300);
                            await db.ExecuteAsync($@"
                                INSERT INTO hf_notification_recipient (notification_id, recipient_kind, recipient_id, delivered_date)
                                SELECT @id, 'admin', a.""Id"", @now FROM ""Admins"" a
                                WHERE a.""IsActive"" AND NOT a.""IsDeleted""
                                  AND ({(roleColumn ? @"coalesce(nullif(a.""RoleName"", ''), 'Admin') = @v OR" : @"@v = 'Admin' OR")} (@v = 'Admin' AND a.""IsSuperAdmin""))
                                ON CONFLICT DO NOTHING", p);
                            break;
                        case "institute":
                            string aud = t.Audience ?? "all";
                            if (aud is "all" or "students")
                                await db.ExecuteAsync(@"
                                    INSERT INTO hf_notification_recipient (notification_id, recipient_kind, recipient_id, delivered_date)
                                    SELECT @id, 'user', s.studentid, @now FROM hf_view_studentsdetails s
                                    WHERE s.instituteid = @n AND coalesce(s.isactive, true)
                                    ON CONFLICT DO NOTHING", p, commandTimeout: 300);
                            if (aud is "all" or "teachers")
                                await db.ExecuteAsync(@"
                                    INSERT INTO hf_notification_recipient (notification_id, recipient_kind, recipient_id, delivered_date)
                                    SELECT @id, 'user', t.teacherid, @now FROM view_hf_teacher_details t
                                    WHERE t.instituteid = @n AND t.isactive
                                    ON CONFLICT DO NOTHING", p);
                            if (aud is "all" or "school")   // the school's own login: users.userid = instituteid
                                await db.ExecuteAsync(@"
                                    INSERT INTO hf_notification_recipient (notification_id, recipient_kind, recipient_id, delivered_date)
                                    SELECT @id, 'user', u.userid, @now FROM users u WHERE u.userid = @n
                                    ON CONFLICT DO NOTHING", p);
                            break;
                        case "student":
                        case "user":
                            await db.ExecuteAsync(@"
                                INSERT INTO hf_notification_recipient (notification_id, recipient_kind, recipient_id, delivered_date)
                                SELECT @id, 'user', u.userid, @now FROM users u WHERE u.userid = @n
                                ON CONFLICT DO NOTHING", p);
                            break;
                        // HEM Sampark participants: took a quiz in the last n days (value = n).
                        // hemsampark_pending: the same people who have not taken quiz n (value = daily entry id) yet.
                        case "hemsampark":
                        case "hemsampark_pending":
                            string pendingFilter = t.Type == "hemsampark_pending"
                                ? "AND NOT EXISTS (SELECT 1 FROM hemsampark_quiz_submissions d WHERE d.daily_entry_id = @n AND d.user_id = s.user_id)"
                                : "";
                            var sp = new { id, now, n, since = now.AddDays(-(t.Type == "hemsampark" ? Math.Clamp(n, 1, 365) : 60)) };
                            await db.ExecuteAsync($@"
                                INSERT INTO hf_notification_recipient (notification_id, recipient_kind, recipient_id, delivered_date)
                                SELECT DISTINCT @id, 'user', u.userid, @now
                                FROM hemsampark_quiz_submissions s
                                JOIN users u ON u.userid::text = s.user_id
                                WHERE s.submitted_at >= @since {pendingFilter}
                                ON CONFLICT DO NOTHING", sp, commandTimeout: 300);
                            await db.ExecuteAsync($@"
                                INSERT INTO hf_notification_recipient (notification_id, recipient_kind, recipient_id, delivered_date)
                                SELECT DISTINCT @id, 'admin', a.""Id"", @now
                                FROM hemsampark_quiz_submissions s
                                JOIN ""Admins"" a ON s.user_id = 'admin:' || a.""Id""::text AND NOT a.""IsDeleted""
                                WHERE s.submitted_at >= @since {pendingFilter}
                                ON CONFLICT DO NOTHING", sp);
                            break;
                        case "admin":
                            await db.ExecuteAsync(@"
                                INSERT INTO hf_notification_recipient (notification_id, recipient_kind, recipient_id, delivered_date)
                                SELECT @id, 'admin', a.""Id"", @now FROM ""Admins"" a WHERE a.""Id"" = @n AND NOT a.""IsDeleted""
                                ON CONFLICT DO NOTHING", p);
                            break;
                    }
                }
                await db.ExecuteAsync(@"
                    UPDATE hf_notification SET status = 'sent', sent_date = @now, error = NULL,
                           recipient_count = (SELECT count(*) FROM hf_notification_recipient r WHERE r.notification_id = @id)
                    WHERE id = @id", new { id, now });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Notification {Id} delivery failed", id);
                await db.ExecuteAsync("UPDATE hf_notification SET status = 'failed', error = @e WHERE id = @id", new { id, e = ex.GetBaseException().Message });
            }
        }

        public async Task<List<long>> QueuedIdsAsync()
        {
            if (!await ReadyAsync()) return new();
            await using var db = Open();
            return (await db.QueryAsync<long>("SELECT id FROM hf_notification WHERE status = 'queued' ORDER BY id LIMIT 200")).ToList();
        }

        private static async Task<bool> AdminRoleColumnAsync(NpgsqlConnection db)
        {
            _adminRoleColumn ??= await db.ExecuteScalarAsync<bool>(
                "SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'Admins' AND column_name = 'RoleName')");
            return _adminRoleColumn.Value;
        }

        // =====================================================================
        // Inbox (the bell)
        // =====================================================================
        public class InboxItem
        {
            public long Id { get; set; }
            public string Title { get; set; } = "";
            public string Message { get; set; } = "";
            public string? Link { get; set; }
            public string Category { get; set; } = "";
            public DateTime CreatedDate { get; set; }
            public bool IsRead { get; set; }
            public DateTime? ReadDate { get; set; }
            public string? CreatedByName { get; set; }
        }

        public async Task<int> UnreadCountAsync(NotificationViewer v)
        {
            await using var db = Open();
            return await db.ExecuteScalarAsync<int>(
                "SELECT count(*)::int FROM hf_notification_recipient WHERE recipient_kind = @Kind AND recipient_id = @Id AND NOT is_read", new { v.Kind, v.Id });
        }

        public async Task<(List<InboxItem> Items, int Total)> InboxAsync(NotificationViewer v, bool unreadOnly, int page, int size)
        {
            size = Math.Clamp(size, 1, 50); page = Math.Max(page, 1);
            await using var db = Open();
            var p = new { v.Kind, v.Id, unreadOnly, size, skip = (page - 1) * size };
            int total = await db.ExecuteScalarAsync<int>(@"
                SELECT count(*)::int FROM hf_notification_recipient
                WHERE recipient_kind = @Kind AND recipient_id = @Id AND (NOT @unreadOnly OR NOT is_read)", p);
            var items = (await db.QueryAsync<InboxItem>(@"
                SELECT n.id, n.title, n.message, n.link, n.category, n.created_date AS CreatedDate,
                       r.is_read AS IsRead, r.read_date AS ReadDate, n.created_by_name AS CreatedByName
                FROM hf_notification_recipient r
                JOIN hf_notification n ON n.id = r.notification_id
                WHERE r.recipient_kind = @Kind AND r.recipient_id = @Id AND (NOT @unreadOnly OR NOT r.is_read)
                ORDER BY r.notification_id DESC
                LIMIT @size OFFSET @skip", p)).ToList();
            return (items, total);
        }

        public async Task<InboxItem?> OneAsync(NotificationViewer v, long id)
        {
            await using var db = Open();
            return await db.QueryFirstOrDefaultAsync<InboxItem>(@"
                SELECT n.id, n.title, n.message, n.link, n.category, n.created_date AS CreatedDate,
                       r.is_read AS IsRead, r.read_date AS ReadDate, n.created_by_name AS CreatedByName
                FROM hf_notification_recipient r JOIN hf_notification n ON n.id = r.notification_id
                WHERE r.recipient_kind = @Kind AND r.recipient_id = @Rid AND r.notification_id = @Nid",
                new { v.Kind, Rid = v.Id, Nid = id });
        }

        /// <summary>Marks one (id) or all (id = null) of the viewer's notifications as read. Returns rows changed.</summary>
        public async Task<int> MarkReadAsync(NotificationViewer v, long? id, bool read = true)
        {
            await using var db = Open();
            return await db.ExecuteAsync(@"
                UPDATE hf_notification_recipient
                SET is_read = @read, read_date = CASE WHEN @read THEN @now END
                WHERE recipient_kind = @Kind AND recipient_id = @Rid
                  AND (@Nid::bigint IS NULL OR notification_id = @Nid) AND is_read <> @read",
                new { v.Kind, Rid = v.Id, Nid = id, read, now = NowIst() });
        }

        // =====================================================================
        // Admin: history and tracking
        // =====================================================================
        public class HistoryRow
        {
            public long Id { get; set; }
            public string Title { get; set; } = "";
            public string Message { get; set; } = "";
            public string? Link { get; set; }
            public string Category { get; set; } = "";
            public string TargetType { get; set; } = "";
            public string? TargetSummary { get; set; }
            public string? CreatedByName { get; set; }
            public string Status { get; set; } = "";
            public string? Error { get; set; }
            public DateTime CreatedDate { get; set; }
            public DateTime? SentDate { get; set; }
            public int RecipientCount { get; set; }
            public int ReadCount { get; set; }
        }

        public async Task<(List<HistoryRow> Items, int Total)> HistoryAsync(string? q, string? category, int page, int size)
        {
            size = Math.Clamp(size, 1, 100); page = Math.Max(page, 1);
            await using var db = Open();
            string s = (q ?? "").Trim();
            string cat = Categories.Contains(category) ? category! : "";
            var p = new { s, like = "%" + s + "%", cat, size, skip = (page - 1) * size };
            const string where = "(@s = '' OR n.title ILIKE @like OR n.message ILIKE @like OR n.target_summary ILIKE @like) AND (@cat = '' OR n.category = @cat)";
            int total = await db.ExecuteScalarAsync<int>($"SELECT count(*)::int FROM hf_notification n WHERE {where}", p);
            var rows = (await db.QueryAsync<HistoryRow>($@"
                SELECT n.id, n.title, n.message, n.link, n.category, n.target_type AS TargetType, n.target_summary AS TargetSummary,
                       n.created_by_name AS CreatedByName, n.status, n.error, n.created_date AS CreatedDate, n.sent_date AS SentDate,
                       n.recipient_count AS RecipientCount,
                       (SELECT count(*) FROM hf_notification_recipient r WHERE r.notification_id = n.id AND r.is_read)::int AS ReadCount
                FROM hf_notification n
                WHERE {where}
                ORDER BY n.id DESC LIMIT @size OFFSET @skip", p)).ToList();
            return (rows, total);
        }

        public async Task<HistoryRow?> HistoryOneAsync(long id)
        {
            await using var db = Open();
            return await db.QueryFirstOrDefaultAsync<HistoryRow>(@"
                SELECT n.id, n.title, n.message, n.link, n.category, n.target_type AS TargetType, n.target_summary AS TargetSummary,
                       n.created_by_name AS CreatedByName, n.status, n.error, n.created_date AS CreatedDate, n.sent_date AS SentDate,
                       n.recipient_count AS RecipientCount,
                       (SELECT count(*) FROM hf_notification_recipient r WHERE r.notification_id = n.id AND r.is_read)::int AS ReadCount
                FROM hf_notification n WHERE n.id = @id", new { id });
        }

        public async Task<List<object>> TargetsAsync(long id)
        {
            await using var db = Open();
            return (await db.QueryAsync(@"SELECT target_type AS type, target_value AS value, audience, target_label AS label
                                          FROM hf_notification_target WHERE notification_id = @id ORDER BY id", new { id }))
                .Select(r => (object)new { type = (string)r.type, value = (string)r.value, audience = (string?)r.audience, label = (string?)r.label }).ToList();
        }

        public class RecipientRow
        {
            public string Kind { get; set; } = "";
            public long RecipientId { get; set; }
            public string? Name { get; set; }
            public string? Detail { get; set; }
            public bool IsRead { get; set; }
            public DateTime? ReadDate { get; set; }
            public DateTime DeliveredDate { get; set; }
        }

        public async Task<(List<RecipientRow> Items, int Total)> RecipientsAsync(long id, string? filter, string? q, int page, int size)
        {
            size = Math.Clamp(size, 1, 200); page = Math.Max(page, 1);
            await using var db = Open();
            string f = filter is "read" or "unread" ? filter : "";
            string s = (q ?? "").Trim();
            var p = new { id, f, s, like = "%" + s + "%", size, skip = (page - 1) * size };
            const string from = @"
                FROM hf_notification_recipient r
                LEFT JOIN users u ON r.recipient_kind = 'user' AND u.userid = r.recipient_id
                LEFT JOIN ""Admins"" a ON r.recipient_kind = 'admin' AND a.""Id"" = r.recipient_id
                WHERE r.notification_id = @id
                  AND (@f = '' OR (@f = 'read' AND r.is_read) OR (@f = 'unread' AND NOT r.is_read))
                  AND (@s = '' OR concat_ws(' ', u.firstname, u.lastname, u.mobileno, a.""FirstName"", a.""LastName"", a.""Email"") ILIKE @like)";
            int total = await db.ExecuteScalarAsync<int>("SELECT count(*)::int " + from, p);
            var rows = (await db.QueryAsync<RecipientRow>(@"
                SELECT r.recipient_kind AS Kind, r.recipient_id AS RecipientId,
                       CASE WHEN r.recipient_kind = 'admin' THEN trim(concat_ws(' ', a.""FirstName"", a.""LastName""))
                            ELSE trim(concat_ws(' ', u.firstname, u.lastname)) END AS Name,
                       CASE WHEN r.recipient_kind = 'admin' THEN coalesce(a.""Email"", 'Admin panel')
                            ELSE coalesce(u.mobileno, u.emailid) END AS Detail,
                       r.is_read AS IsRead, r.read_date AS ReadDate, r.delivered_date AS DeliveredDate " + from + @"
                ORDER BY r.is_read, r.read_date DESC NULLS LAST, r.id
                LIMIT @size OFFSET @skip", p)).ToList();
            return (rows, total);
        }

        // =====================================================================
        // Admin: pick recipients
        // =====================================================================
        public async Task<List<object>> OptionsAsync(string type, string? q)
        {
            await using var db = Open();
            string s = (q ?? "").Trim();
            var p = new { s, like = "%" + s + "%", n = long.TryParse(s, out var num) ? num : -1 };
            IEnumerable<dynamic> rows = type switch
            {
                "role" => await db.QueryAsync(@"
                    SELECT r.""Name"" AS value, r.""Name"" AS label,
                           (SELECT count(*) FROM aspnetuserroles ur WHERE ur.roleid = r.id)::text || ' users' AS sub
                    FROM aspnetroles r WHERE (@s = '' OR r.""Name"" ILIKE @like) ORDER BY r.""Name"" LIMIT 50", p),
                "institute" => await db.QueryAsync(@"
                    SELECT i.instituteid::text AS value, i.""Name"" AS label, 'School ID ' || i.instituteid AS sub
                    FROM wj_institutes i
                    WHERE (@s = '' OR i.""Name"" ILIKE @like OR i.instituteid = @n)
                    ORDER BY i.""Name"" LIMIT 30", p),
                "student" => await db.QueryAsync(@"
                    SELECT s.studentid::text AS value,
                           trim(concat_ws(' ', s.firstname, s.lastname)) AS label,
                           concat_ws(' · ', s.institutename, CASE WHEN s.standard IS NOT NULL THEN 'Std ' || trim(s.standard) END,
                                     CASE WHEN coalesce(s.division,'') <> '' THEN 'Div ' || s.division END, s.username) AS sub
                    FROM hf_view_studentsdetails s
                    WHERE @s <> '' AND (concat_ws(' ', s.firstname, s.lastname) ILIKE @like OR s.username ILIKE @like
                                        OR s.mobileno ILIKE @like OR s.studentid = @n)
                    ORDER BY 2 LIMIT 30", p),
                "user" => await db.QueryAsync(@"
                    SELECT u.userid::text AS value, trim(concat_ws(' ', u.firstname, u.lastname)) AS label,
                           concat_ws(' · ', (SELECT string_agg(r.""Name"", ', ') FROM aspnetuserroles ur JOIN aspnetroles r ON r.id = ur.roleid
                                             WHERE ur.userid = u.aspnetuserid), u.mobileno) AS sub
                    FROM users u
                    WHERE @s <> '' AND (concat_ws(' ', u.firstname, u.lastname) ILIKE @like OR u.mobileno ILIKE @like
                                        OR u.emailid ILIKE @like OR u.userid = @n)
                    ORDER BY 2 LIMIT 30", p),
                "admin" => await db.QueryAsync(@"
                    SELECT a.""Id""::text AS value, trim(concat_ws(' ', a.""FirstName"", a.""LastName"")) AS label, a.""Email"" AS sub
                    FROM ""Admins"" a
                    WHERE a.""IsActive"" AND NOT a.""IsDeleted""
                      AND (@s = '' OR concat_ws(' ', a.""FirstName"", a.""LastName"", a.""Email"") ILIKE @like)
                    ORDER BY 2 LIMIT 30", p),
                _ => throw new NotificationException("Unknown target type.")
            };
            return rows.Select(r => (object)new { value = (string)r.value, label = (string?)r.label ?? "", sub = (string?)r.sub }).ToList();
        }

        /// <summary>How many people a choice reaches right now (shown before sending).</summary>
        public async Task<int> EstimateAsync(List<NotificationTarget> targets)
        {
            await using var db = Open();
            bool roleColumn = await AdminRoleColumnAsync(db);
            var parts = new List<string>();
            var dp = new DynamicParameters();
            int i = 0;
            foreach (var t in targets.Take(500))
            {
                string v = "v" + i, n = "n" + i; i++;
                dp.Add(v, t.Value); dp.Add(n, long.TryParse(t.Value, out long x) ? x : -1);
                switch (t.Type)
                {
                    case "role":
                        parts.Add($@"SELECT 'user', u.userid::bigint FROM users u JOIN aspnetuserroles ur ON ur.userid = u.aspnetuserid
                                     JOIN aspnetroles r ON r.id = ur.roleid AND r.""Name"" = @{v} WHERE coalesce(u.isactive::text, '1') NOT IN ('0', 'false')");
                        parts.Add($@"SELECT 'admin', a.""Id"" FROM ""Admins"" a WHERE a.""IsActive"" AND NOT a.""IsDeleted""
                                     AND ({(roleColumn ? $@"coalesce(nullif(a.""RoleName"", ''), 'Admin') = @{v} OR" : $"@{v} = 'Admin' OR")} (@{v} = 'Admin' AND a.""IsSuperAdmin""))");
                        break;
                    case "institute":
                        string aud = t.Audience ?? "all";
                        if (aud is "all" or "students") parts.Add($"SELECT 'user', s.studentid::bigint FROM hf_view_studentsdetails s WHERE s.instituteid = @{n} AND coalesce(s.isactive, true)");
                        if (aud is "all" or "teachers") parts.Add($"SELECT 'user', t.teacherid::bigint FROM view_hf_teacher_details t WHERE t.instituteid = @{n} AND t.isactive");
                        if (aud is "all" or "school") parts.Add($"SELECT 'user', u.userid::bigint FROM users u WHERE u.userid = @{n}");
                        break;
                    case "admin":
                        parts.Add($@"SELECT 'admin', a.""Id"" FROM ""Admins"" a WHERE a.""Id"" = @{n} AND NOT a.""IsDeleted""");
                        break;
                    default:
                        parts.Add($"SELECT 'user', u.userid::bigint FROM users u WHERE u.userid = @{n}");
                        break;
                }
            }
            if (parts.Count == 0) return 0;
            return await db.ExecuteScalarAsync<int>($"SELECT count(*)::int FROM ({string.Join(" UNION ", parts)}) z", dp, commandTimeout: 60);
        }
    }

    /// <summary>Delivers queued notifications in the background (also picks up ones left after a restart).</summary>
    public class NotificationWorker : BackgroundService
    {
        private readonly NotificationQueue _queue;
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<NotificationWorker> _logger;

        public NotificationWorker(NotificationQueue queue, IServiceScopeFactory scopes, ILogger<NotificationWorker> logger)
        {
            _queue = queue; _scopes = scopes; _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _ = Task.Run(() => SweepLoopAsync(stoppingToken), stoppingToken);
            await foreach (long id in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<NotificationService>().DeliverAsync(id, stoppingToken);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { _logger.LogError(ex, "Notification worker failed for {Id}", id); }
            }
        }

        /// <summary>Re-queues notifications still waiting (app restarted before they were delivered).</summary>
        private async Task SweepLoopAsync(CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromSeconds(20), ct).ContinueWith(_ => { });
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    var svc = scope.ServiceProvider.GetRequiredService<NotificationService>();
                    foreach (long id in await svc.QueuedIdsAsync()) _queue.Enqueue(id);
                }
                catch (Exception ex) { _logger.LogDebug(ex, "Notification sweep skipped"); }
                await Task.Delay(TimeSpan.FromMinutes(5), ct).ContinueWith(_ => { });
            }
        }
    }
}

namespace HemFoundation.Services.Notifications
{
    /// <summary>
    /// One-line hook for existing modules: tell the admin team that something happened.
    /// Call it only after the action has been saved. Never throws.
    /// </summary>
    public static class AdminAlerts
    {
        public static async Task SendAsync(HttpContext http, string category, string eventKey, string title, string message, string link,
                                           long? byUserId = null, string? byName = null)
        {
            try
            {
                var svc = http.RequestServices.GetService<NotificationService>();
                if (svc == null) return;
                await svc.TryPublishAsync(new NotificationRequest
                {
                    Category = category,
                    EventKey = eventKey,
                    Title = title,
                    Message = message,
                    Link = link,
                    Targets = new() { NotificationTarget.Role("Admin") },
                    CreatedByKind = NotificationViewer.User,
                    CreatedById = byUserId,
                    CreatedByName = byName
                });
            }
            catch { /* a notification must never break the action that succeeded */ }
        }

        public static string Money(decimal? amount) =>
            amount.HasValue
                ? "₹" + amount.Value.ToString(decimal.Truncate(amount.Value) == amount.Value ? "#,##,##0" : "#,##,##0.00", System.Globalization.CultureInfo.GetCultureInfo("en-IN"))
                : "";

        public static string Name(string? first, string? last, string fallback) =>
            (string.Join(" ", new[] { first, last }.Where(x => !string.IsNullOrWhiteSpace(x))).Trim()) is { Length: > 0 } n ? n : fallback;
    }
}
