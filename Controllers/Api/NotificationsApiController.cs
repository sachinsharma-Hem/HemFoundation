using HemFoundation.Services.Notifications;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace HemFoundation.Controllers.Api
{
    /// <summary>
    /// Notifications. /api/notifications/* = the logged-in person's own inbox (bell);
    /// /api/notifications/admin/* = send and track (admin panel accounts only).
    /// </summary>
    [Route("api/notifications")]
    [ApiController]
    public class NotificationsApiController : ControllerBase, IAsyncActionFilter
    {
        private readonly NotificationService _svc;
        private readonly ILogger<NotificationsApiController> _logger;
        private NotificationViewer _me;

        public NotificationsApiController(NotificationService svc, ILogger<NotificationsApiController> logger)
        {
            _svc = svc;
            _logger = logger;
        }

        private IActionResult Fail(int status, string message) => StatusCode(status, new { success = false, message });

        [NonAction]
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            _me = NotificationViewer.From(HttpContext);
            if (!_me.IsValid) { context.Result = Fail(401, "Your session has expired. Please log in again."); return; }
            if (!HttpMethods.IsGet(Request.Method) && !Request.Headers.ContainsKey("X-Requested-With")) { context.Result = Fail(400, "Invalid request."); return; }
            if ((Request.Path.Value ?? "").Contains("/notifications/admin", StringComparison.OrdinalIgnoreCase) && !_me.IsAdmin)
            { context.Result = Fail(403, "Only admin accounts can manage notifications."); return; }
            try
            {
                if (!await _svc.ReadyAsync())
                {
                    // bell polling stays quiet until the tables exist
                    context.Result = HttpMethods.IsGet(Request.Method) && Request.Path.Value!.EndsWith("/summary", StringComparison.OrdinalIgnoreCase)
                        ? Ok(new { success = true, ready = false, unread = 0 })
                        : Fail(503, "Notifications are not set up yet. Run Data/Scripts/RunOnce_Notifications_2026_12_04.sql.");
                    return;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Notification set-up check failed");
                context.Result = Fail(500, "Something went wrong. Please try again.");
                return;
            }
            await next();
        }

        private async Task<IActionResult> Run(Func<Task<IActionResult>> work)
        {
            try { return await work(); }
            catch (NotificationService.NotificationException ex) { return Fail(400, ex.Message); }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Notification API error");
                var env = HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>();
                return Fail(500, env.IsDevelopment() ? "Server error: " + ex.GetBaseException().Message : "Something went wrong. Please try again.");
            }
        }

        // =====================================================================
        // My notifications
        // =====================================================================
        /// <summary>Unread count + the newest few: what the bell polls.</summary>
        [HttpGet("summary")]
        public Task<IActionResult> Summary(int take = 8) => Run(async () =>
        {
            var (items, _) = await _svc.InboxAsync(_me, false, 1, Math.Clamp(take, 1, 20));
            return Ok(new { success = true, ready = true, unread = await _svc.UnreadCountAsync(_me), latestId = items.FirstOrDefault()?.Id ?? 0, items });
        });

        [HttpGet("")]
        public Task<IActionResult> List(bool unread = false, int page = 1, int size = 20) => Run(async () =>
        {
            var (items, total) = await _svc.InboxAsync(_me, unread, page, size);
            return Ok(new { success = true, items, total, page, size, unreadCount = await _svc.UnreadCountAsync(_me) });
        });

        [HttpGet("{id:long}")]
        public Task<IActionResult> One(long id) => Run(async () =>
        {
            var n = await _svc.OneAsync(_me, id);
            return n == null ? Fail(404, "Notification not found.") : Ok(new { success = true, item = n });
        });

        public class ReadIn { public bool Read { get; set; } = true; }

        [HttpPost("{id:long}/read")]
        public Task<IActionResult> Read(long id, [FromBody] ReadIn? body) => Run(async () =>
        {
            if (await _svc.OneAsync(_me, id) == null) return Fail(404, "Notification not found.");
            await _svc.MarkReadAsync(_me, id, body?.Read ?? true);
            return Ok(new { success = true, unread = await _svc.UnreadCountAsync(_me) });
        });

        [HttpPost("read-all")]
        public Task<IActionResult> ReadAll() => Run(async () =>
        {
            int n = await _svc.MarkReadAsync(_me, null);
            return Ok(new { success = true, changed = n, unread = 0, message = n > 0 ? $"{n} notification{(n > 1 ? "s" : "")} marked as read." : "Nothing new." });
        });

        // =====================================================================
        // Admin: send and track
        // =====================================================================
        [HttpGet("admin/options")]
        public Task<IActionResult> Options(string type, string? q) => Run(async () =>
            Ok(new { success = true, items = await _svc.OptionsAsync((type ?? "").ToLowerInvariant(), q) }));

        public class SendIn
        {
            public string? Title { get; set; }
            public string? Message { get; set; }
            public string? Link { get; set; }
            public string? TargetType { get; set; }
            public string? Audience { get; set; }
            public List<NotificationTarget>? Targets { get; set; }
            public bool DryRun { get; set; }
        }

        private static List<NotificationTarget> Targets(SendIn m)
        {
            string type = (m.TargetType ?? "").Trim().ToLowerInvariant();
            if (!NotificationService.TargetTypes.Contains(type)) throw new NotificationService.NotificationException("Choose who gets this notification.");
            return (m.Targets ?? new()).Select(t => new NotificationTarget
            {
                Type = type,
                Value = (t.Value ?? "").Trim(),
                Label = t.Label,
                Audience = type == "institute" ? (string.IsNullOrWhiteSpace(m.Audience) ? "all" : m.Audience.Trim().ToLowerInvariant()) : null
            }).ToList();
        }

        /// <summary>How many people the current choice reaches.</summary>
        [HttpPost("admin/estimate")]
        public Task<IActionResult> Estimate([FromBody] SendIn m) => Run(async () =>
            Ok(new { success = true, count = await _svc.EstimateAsync(Targets(m)) }));

        [HttpPost("admin/send")]
        public Task<IActionResult> Send([FromBody] SendIn m) => Run(async () =>
        {
            if (m == null) return Fail(400, "Invalid request.");
            var targets = Targets(m);
            int reach = await _svc.EstimateAsync(targets);
            if (reach == 0) return Fail(400, "Nobody matches this choice, so nothing was sent.");
            var s = HttpContext.Session;
            string name = (s.GetString("UserFullName") ?? "").Trim();
            long? id = await _svc.PublishAsync(new NotificationRequest
            {
                Title = m.Title ?? "",
                Message = m.Message ?? "",
                Link = m.Link,
                Category = "manual",
                Targets = targets,
                CreatedByKind = NotificationViewer.Admin,
                CreatedById = _me.Id,
                CreatedByName = name.Length > 0 ? name : "Admin"
            });
            return Ok(new { success = true, id, reach, message = $"Notification is being sent to {reach} {(reach == 1 ? "person" : "people")}." });
        });

        [HttpGet("admin/history")]
        public Task<IActionResult> History(string? q, string? category, int page = 1, int size = 20) => Run(async () =>
        {
            var (items, total) = await _svc.HistoryAsync(q, category, page, size);
            return Ok(new { success = true, items, total, page, size });
        });

        [HttpGet("admin/history/{id:long}")]
        public Task<IActionResult> HistoryOne(long id, string? filter, string? q, int page = 1, int size = 50) => Run(async () =>
        {
            var n = await _svc.HistoryOneAsync(id);
            if (n == null) return Fail(404, "Notification not found.");
            var (recipients, total) = await _svc.RecipientsAsync(id, filter, q, page, size);
            return Ok(new { success = true, item = n, targets = await _svc.TargetsAsync(id), recipients, total, page, size });
        });
    }
}
