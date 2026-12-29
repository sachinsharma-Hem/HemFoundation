using Dapper;
using HemFoundation.Services.AttendanceMail;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace HemFoundation.Controllers.Api
{
    /// <summary>
    /// Attendance Mail Trigger (Affiliate Attendance page): schedules that e-mail the
    /// attendance report, and optionally the performance report, as Excel files.
    /// Admin panel accounts only.
    /// </summary>
    [Route("api/attendance-mail")]
    [ApiController]
    public class AttendanceMailApiController : ControllerBase
    {
        private const string MissingTableMessage =
            "Run Data/Scripts/RunOnce_AttendanceMail_2026_12_29.sql once to turn on attendance mails.";

        private readonly AttendanceMailService _service;

        public AttendanceMailApiController(AttendanceMailService service) => _service = service;

        private long? AdminId() =>
            long.TryParse(HttpContext.Session.GetString("AdminId"), out var id) && id > 0 ? id : null;

        private IActionResult AdminOnly() =>
            Unauthorized(new { success = false, message = "Admin login required." });

        public sealed class ScheduleRequest
        {
            public long Id { get; set; }
            public string? Name { get; set; }
            public long? RecipientAffiliateId { get; set; }
            public string? RecipientName { get; set; }
            public string? Emails { get; set; }
            public List<long>? AffiliateIds { get; set; }
            public string? Frequency { get; set; }
            public int WeekStartDay { get; set; } = 1;
            public int SendHour { get; set; } = 9;
            public bool IncludePerformance { get; set; }
            public bool IsActive { get; set; } = true;
        }

        [HttpGet("affiliates")]
        public async Task<IActionResult> Affiliates()
        {
            if (AdminId() == null) return AdminOnly();
            var list = await _service.AffiliatesAsync();
            return Ok(new { success = true, data = list });
        }

        [HttpGet("schedules")]
        public async Task<IActionResult> Schedules()
        {
            if (AdminId() == null) return AdminOnly();
            try
            {
                await using var conn = _service.Connection();
                var rows = (await conn.QueryAsync<AttendanceMailSchedule>(
                    $"SELECT {AttendanceMailColumns.Select} FROM {AttendanceMailService.Table} WHERE NOT is_deleted ORDER BY id DESC")).ToList();

                var names = (await _service.AffiliatesAsync()).ToDictionary(a => a.AffiliateId, a => a.AffiliateName);
                var now = AttendanceMailService.NowIst();
                var data = rows.Select(s =>
                {
                    var ids = s.AffiliateIdList();
                    return new
                    {
                        s.Id, s.Name, s.RecipientAffiliateId, s.RecipientName, s.Emails, s.Frequency, s.WeekStartDay,
                        s.SendHour, s.IncludePerformance, s.IsActive, s.LastStatus, s.LastError,
                        affiliateIds = ids,
                        affiliateNames = ids.Select(i => names.TryGetValue(i, out var n) ? n : $"#{i}").ToList(),
                        lastSentOn = s.LastSentOn?.ToString("dd MMM yyyy, hh:mm tt"),
                        nextSendAt = s.IsActive ? AttendanceMailService.NextSendAt(s, now).ToString("dd MMM yyyy, hh:mm tt") : null
                    };
                });
                return Ok(new { success = true, data });
            }
            catch (PostgresException ex) when (ex.SqlState == "42P01")
            {
                return Ok(new { success = true, missingTable = true, message = MissingTableMessage, data = Array.Empty<object>() });
            }
        }

        [HttpPost("save")]
        public async Task<IActionResult> Save([FromBody] ScheduleRequest req)
        {
            var adminId = AdminId();
            if (adminId == null) return AdminOnly();
            if (req == null) return BadRequest(new { success = false, message = "Nothing to save." });

            var emails = AttendanceMailService.ParseEmails(req.Emails, out var emailError);
            if (emailError != null) return BadRequest(new { success = false, message = emailError });

            string frequency = AttendanceMailService.Frequencies.FirstOrDefault(f =>
                string.Equals(f, req.Frequency?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? "";
            if (frequency == "") return BadRequest(new { success = false, message = "Please choose Weekly, Monthly or Quarterly." });
            if (req.WeekStartDay is < 0 or > 6) return BadRequest(new { success = false, message = "Please choose the day the week starts." });
            if (req.SendHour is < 0 or > 23) return BadRequest(new { success = false, message = "Please choose a valid send time." });

            var affiliates = await _service.AffiliatesAsync();
            var known = affiliates.Select(a => a.AffiliateId).ToHashSet();
            var ids = (req.AffiliateIds ?? new()).Where(known.Contains).Distinct().ToList();

            string? recipientName = req.RecipientName?.Trim();
            if (req.RecipientAffiliateId is > 0)
            {
                var rec = affiliates.FirstOrDefault(a => a.AffiliateId == req.RecipientAffiliateId);
                if (rec == null) return BadRequest(new { success = false, message = "The selected affiliate was not found." });
                if (string.IsNullOrWhiteSpace(recipientName)) recipientName = rec.AffiliateName;
            }
            if (recipientName?.Length > 150) recipientName = recipientName[..150];

            string name = string.IsNullOrWhiteSpace(req.Name)
                ? $"{frequency} attendance report{(string.IsNullOrWhiteSpace(recipientName) ? "" : " to " + recipientName)}"
                : req.Name.Trim();
            if (name.Length > 150) name = name[..150];

            var draft = new AttendanceMailSchedule { Frequency = frequency, WeekStartDay = req.WeekStartDay, SendHour = req.SendHour };
            // The first mail goes at the next scheduled time, not straight away ("Send now" is for that).
            string currentKey = AttendanceMailService.LastCompletedPeriod(draft, AttendanceMailService.NowIst()).Key;

            var p = new
            {
                id = req.Id,
                name,
                rid = req.RecipientAffiliateId is > 0 ? req.RecipientAffiliateId : null,
                rname = string.IsNullOrWhiteSpace(recipientName) ? null : recipientName,
                emails = string.Join(", ", emails),
                ids = string.Join(",", ids),
                frequency,
                wsd = req.WeekStartDay,
                hour = req.SendHour,
                perf = req.IncludePerformance,
                active = req.IsActive,
                key = currentKey,
                admin = adminId.Value
            };

            try
            {
                await using var conn = _service.Connection();
                if (req.Id > 0)
                {
                    // A changed schedule starts counting from now as well.
                    int n = await conn.ExecuteAsync($@"
                        UPDATE {AttendanceMailService.Table} SET
                            name = @name, recipient_affiliate_id = @rid, recipient_name = @rname, emails = @emails,
                            affiliate_ids = @ids, frequency = @frequency, week_start_day = @wsd, send_hour = @hour,
                            include_performance = @perf, is_active = @active, updated_by = @admin, updated_on = now(),
                            last_period_key = CASE WHEN frequency <> @frequency OR week_start_day <> @wsd OR send_hour <> @hour
                                                   THEN @key ELSE last_period_key END
                        WHERE id = @id AND NOT is_deleted", p);
                    if (n == 0) return NotFound(new { success = false, message = "Schedule not found." });
                    return Ok(new { success = true, id = req.Id, message = "Schedule updated." });
                }

                long newId = await conn.ExecuteScalarAsync<long>($@"
                    INSERT INTO {AttendanceMailService.Table}
                        (name, recipient_affiliate_id, recipient_name, emails, affiliate_ids, frequency, week_start_day,
                         send_hour, include_performance, is_active, last_period_key, created_by)
                    VALUES (@name, @rid, @rname, @emails, @ids, @frequency, @wsd, @hour, @perf, @active, @key, @admin)
                    RETURNING id", p);
                return Ok(new { success = true, id = newId, message = "Schedule saved." });
            }
            catch (PostgresException ex) when (ex.SqlState == "42P01")
            {
                return BadRequest(new { success = false, message = MissingTableMessage });
            }
        }

        [HttpPost("{id:long}/toggle")]
        public async Task<IActionResult> Toggle(long id)
        {
            if (AdminId() == null) return AdminOnly();
            await using var conn = _service.Connection();
            var active = await conn.ExecuteScalarAsync<bool?>(
                $"UPDATE {AttendanceMailService.Table} SET is_active = NOT is_active, updated_on = now() WHERE id = @id AND NOT is_deleted RETURNING is_active",
                new { id });
            if (active == null) return NotFound(new { success = false, message = "Schedule not found." });
            return Ok(new { success = true, isActive = active, message = active.Value ? "Schedule turned on." : "Schedule paused." });
        }

        /// <summary>Removes the schedule from the list (the row is kept, marked deleted).</summary>
        [HttpPost("{id:long}/delete")]
        public async Task<IActionResult> Delete(long id)
        {
            var adminId = AdminId();
            if (adminId == null) return AdminOnly();
            await using var conn = _service.Connection();
            int n = await conn.ExecuteAsync(
                $"UPDATE {AttendanceMailService.Table} SET is_deleted = true, is_active = false, updated_by = @admin, updated_on = now() WHERE id = @id AND NOT is_deleted",
                new { id, admin = adminId.Value });
            return n == 0 ? NotFound(new { success = false, message = "Schedule not found." }) : Ok(new { success = true, message = "Schedule removed." });
        }

        /// <summary>Sends the last full period's report straight away (does not change the schedule).</summary>
        [HttpPost("{id:long}/send-now")]
        public async Task<IActionResult> SendNow(long id)
        {
            if (AdminId() == null) return AdminOnly();
            await using var conn = _service.Connection();
            var s = await conn.QueryFirstOrDefaultAsync<AttendanceMailSchedule>(
                $"SELECT {AttendanceMailColumns.Select} FROM {AttendanceMailService.Table} WHERE id = @id AND NOT is_deleted", new { id });
            if (s == null) return NotFound(new { success = false, message = "Schedule not found." });

            var period = AttendanceMailService.LastCompletedPeriod(s, AttendanceMailService.NowIst());
            try
            {
                await _service.SendAsync(s, period);
                await conn.ExecuteAsync(
                    $"UPDATE {AttendanceMailService.Table} SET last_sent_on = @now, last_status = @status, last_error = NULL WHERE id = @id",
                    new { now = AttendanceMailService.NowIst(), status = $"Sent now ({period.Label})", id });
                return Ok(new { success = true, message = $"Report for {period.Label} sent to {s.Emails}." });
            }
            catch (Exception ex)
            {
                await conn.ExecuteAsync(
                    $"UPDATE {AttendanceMailService.Table} SET last_status = @status, last_error = @error WHERE id = @id",
                    new { status = $"Failed ({period.Label})", error = ex.Message, id });
                return StatusCode(500, new { success = false, message = "The mail could not be sent: " + ex.Message });
            }
        }

        /// <summary>Downloads the attendance Excel of the last full period, to check it before mailing.</summary>
        [HttpGet("{id:long}/preview")]
        public async Task<IActionResult> Preview(long id, [FromQuery] string report = "attendance")
        {
            if (AdminId() == null) return AdminOnly();
            await using var conn = _service.Connection();
            var s = await conn.QueryFirstOrDefaultAsync<AttendanceMailSchedule>(
                $"SELECT {AttendanceMailColumns.Select} FROM {AttendanceMailService.Table} WHERE id = @id AND NOT is_deleted", new { id });
            if (s == null) return NotFound();

            const string xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
            if (report == "performance")
                return File(await _service.PerformanceWorkbookAsync(s.AffiliateIdList()), xlsx,
                    $"Affiliate_Performance_{AttendanceMailService.NowIst():yyyy-MM-dd}.xlsx");

            var period = AttendanceMailService.LastCompletedPeriod(s, AttendanceMailService.NowIst());
            var book = await _service.AttendanceWorkbookAsync(period.From, period.To, s.AffiliateIdList());
            return File(book.File, xlsx, $"Attendance_Report_{period.From:yyyy-MM-dd}_to_{period.To:yyyy-MM-dd}.xlsx");
        }
    }
}
