using System.Net.Mail;
using System.Text;
using ClosedXML.Excel;
using Dapper;
using HemFoundation.Controllers;
using HemFoundation.Controllers.Api;
using HemFoundation.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HemFoundation.Services.AttendanceMail
{
    /// <summary>One row of public.hf_attendance_mail_schedule.</summary>
    public sealed class AttendanceMailSchedule
    {
        public long Id { get; set; }
        public string? Name { get; set; }
        public long? RecipientAffiliateId { get; set; }
        public string? RecipientName { get; set; }
        public string Emails { get; set; } = "";
        public string? AffiliateIds { get; set; }          // comma separated; empty = all affiliates
        public string Frequency { get; set; } = "Weekly";   // Weekly / Monthly / Quarterly
        public int WeekStartDay { get; set; } = 1;           // 0 = Sunday ... 6 = Saturday
        public int SendHour { get; set; } = 9;               // IST hour, 0-23
        public bool IncludePerformance { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime? LastSentOn { get; set; }
        public string? LastPeriodKey { get; set; }
        public string? LastStatus { get; set; }
        public string? LastError { get; set; }
        public DateTime CreatedOn { get; set; }

        public List<long> AffiliateIdList() =>
            (AffiliateIds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => long.TryParse(x, out var n) ? n : 0).Where(n => n > 0).Distinct().ToList();
    }

    public readonly record struct ReportPeriod(DateTime From, DateTime To, string Key, DateTime DueAt)
    {
        public string Label => $"{From:dd MMM yyyy} – {To:dd MMM yyyy}";
    }

    /// <summary>
    /// Attendance (and optional affiliate performance) report by e-mail, on a weekly,
    /// monthly or quarterly schedule. The figures are worked out the same way as the
    /// Affiliate Attendance page (present / approved leave / pending leave / absent).
    /// </summary>
    public sealed class AttendanceMailService
    {
        public const string Table = "public.hf_attendance_mail_schedule";
        public static readonly string[] Frequencies = { "Weekly", "Monthly", "Quarterly" };

        private readonly ApplicationDbContext _context;
        private readonly string _connectionString;
        private readonly ILogger<AttendanceMailService> _logger;

        public AttendanceMailService(ApplicationDbContext context, IConfiguration configuration, ILogger<AttendanceMailService> logger)
        {
            _context = context;
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                                ?? throw new InvalidOperationException("DefaultConnection is not configured.");
            _logger = logger;
        }

        public NpgsqlConnection Connection() => new(_connectionString);

        public static DateTime NowIst()
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "India Standard Time" : "Asia/Kolkata");
            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone);
        }

        // ------------------------------------------------------------------
        // Periods
        // ------------------------------------------------------------------

        /// <summary>The last full period before "now" and when its mail is due.</summary>
        public static ReportPeriod LastCompletedPeriod(AttendanceMailSchedule s, DateTime nowIst)
        {
            var today = nowIst.Date;
            int hour = Math.Clamp(s.SendHour, 0, 23);

            switch (s.Frequency)
            {
                case "Monthly":
                {
                    var thisMonth = new DateTime(today.Year, today.Month, 1);
                    var from = thisMonth.AddMonths(-1);
                    return new ReportPeriod(from, thisMonth.AddDays(-1), $"M:{from:yyyy-MM}", thisMonth.AddHours(hour));
                }
                case "Quarterly":
                {
                    var thisQuarter = new DateTime(today.Year, ((today.Month - 1) / 3) * 3 + 1, 1);
                    var from = thisQuarter.AddMonths(-3);
                    return new ReportPeriod(from, thisQuarter.AddDays(-1), $"Q:{from.Year}-Q{(from.Month - 1) / 3 + 1}", thisQuarter.AddHours(hour));
                }
                default:
                {
                    int startDay = Math.Clamp(s.WeekStartDay, 0, 6);
                    int back = ((int)today.DayOfWeek - startDay + 7) % 7;
                    var thisWeek = today.AddDays(-back);
                    var from = thisWeek.AddDays(-7);
                    return new ReportPeriod(from, thisWeek.AddDays(-1), $"W:{from:yyyy-MM-dd}", thisWeek.AddHours(hour));
                }
            }
        }

        /// <summary>When the next mail goes out (for the list on the page).</summary>
        public static DateTime NextSendAt(AttendanceMailSchedule s, DateTime nowIst)
        {
            var last = LastCompletedPeriod(s, nowIst);
            if (last.Key != s.LastPeriodKey && nowIst < last.DueAt) return last.DueAt;
            if (last.Key != s.LastPeriodKey) return nowIst;          // due now, goes on the next check
            return s.Frequency switch
            {
                "Monthly" => last.DueAt.AddMonths(1),
                "Quarterly" => last.DueAt.AddMonths(3),
                _ => last.DueAt.AddDays(7)
            };
        }

        public static List<string> ParseEmails(string? text, out string? error)
        {
            error = null;
            var list = new List<string>();
            foreach (var part in (text ?? "").Split(new[] { ',', ';', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    var address = new MailAddress(part);
                    if (address.Address != part || !part.Contains('.')) throw new FormatException();
                    if (!list.Contains(part, StringComparer.OrdinalIgnoreCase)) list.Add(part);
                }
                catch
                {
                    error = $"\"{part}\" is not a valid email address.";
                    return list;
                }
            }
            if (list.Count == 0) error = "Please enter at least one email address.";
            else if (list.Count > 20) error = "Please enter 20 email addresses or fewer.";
            return list;
        }

        // ------------------------------------------------------------------
        // Affiliates
        // ------------------------------------------------------------------

        public sealed record AffiliateOption(long AffiliateId, string AffiliateName, string? Email, bool InAttendance);

        /// <summary>Every affiliate with name and email; InAttendance = shown on the attendance page (5+ schools).</summary>
        public async Task<List<AffiliateOption>> AffiliatesAsync()
        {
            var affiliates = await _context.View_HF_Affiliate.AsNoTracking()
                .Where(x => x.InstituteID > 0)
                .Where(x => _context.ActiveUserIds().Contains(x.InstituteID))   // inactive affiliates are not listed
                .Select(x => new { Id = (long)x.InstituteID, x.FirstName, x.LastName, x.SchoolCount })
                .ToListAsync();

            var ids = affiliates.Select(a => (int)a.Id).Distinct().ToList();
            var emails = await _context.Users.AsNoTracking()
                .Where(u => ids.Contains(u.UserID))
                .Select(u => new { u.UserID, u.EmailID })
                .ToListAsync();
            var emailById = emails.GroupBy(e => (long)e.UserID).ToDictionary(g => g.Key, g => g.First().EmailID);

            return affiliates
                .GroupBy(a => a.Id)
                .Select(g =>
                {
                    var a = g.First();
                    var name = $"{a.FirstName} {a.LastName}".Trim();
                    return new AffiliateOption(a.Id, string.IsNullOrWhiteSpace(name) ? $"Affiliate {a.Id}" : name,
                        emailById.TryGetValue(a.Id, out var e) ? e?.Trim() : null, g.Max(x => x.SchoolCount) >= 5);
                })
                .OrderBy(a => a.AffiliateName)
                .ToList();
        }

        // ------------------------------------------------------------------
        // Attendance Excel
        // ------------------------------------------------------------------

        private sealed class SummaryRow
        {
            public string Name = "", Code = "";
            public int Present, Leave, Pending, Absent;
            public double Hours;
        }

        public async Task<(byte[] File, int Affiliates, int Present, int Absent)> AttendanceWorkbookAsync(
            DateTime from, DateTime to, List<long> affiliateIds)
        {
            var affiliates = (await AffiliatesAsync()).Where(a => a.InAttendance).ToList();
            if (affiliateIds.Count > 0) affiliates = affiliates.Where(a => affiliateIds.Contains(a.AffiliateId)).ToList();
            var ids = affiliates.Select(a => a.AffiliateId).ToList();

            var logs = await _context.AffiliateAttendances.AsNoTracking()
                .Where(a => !a.IsDeleted && ids.Contains(a.AffiliateId) && a.AttendanceDate >= from && a.AttendanceDate <= to)
                .OrderBy(a => a.AttendanceDate).ThenBy(a => a.PunchInTime)
                .Select(a => new { a.AffiliateId, a.AttendanceDate, a.PunchInTime, a.PunchOutTime, a.PunchInLocation, a.PunchOutLocation, a.TotalHoursWorked, a.Status, a.PunchOutMode })
                .ToListAsync();

            var leaves = await _context.AffiliateLeaves.AsNoTracking()
                .Where(x => !x.IsDeleted && x.Status != "Rejected" && ids.Contains(x.AffiliateId) && x.FromDate <= to && x.ToDate >= from)
                .Select(x => new { x.AffiliateId, x.FromDate, x.ToDate, x.Status })
                .ToListAsync();

            var intIds = ids.Where(x => x <= int.MaxValue).Select(x => (int)x).ToList();
            var codes = (await _context.Users.AsNoTracking().Where(u => intIds.Contains(u.UserID))
                    .Select(u => new { u.UserID, u.UserCode }).ToListAsync())
                .GroupBy(u => (long)u.UserID).ToDictionary(g => g.Key, g => g.First().UserCode);

            var today = NowIst().Date;
            var summary = affiliates.Select(a =>
            {
                var mine = logs.Where(l => l.AffiliateId == a.AffiliateId).ToList();
                var present = mine.Select(l => l.AttendanceDate.Date).ToHashSet();
                var spans = leaves.Where(l => l.AffiliateId == a.AffiliateId)
                    .Select(l => new AffiliateAttendanceApiController.LeaveSpan { FromDate = l.FromDate, ToDate = l.ToDate, Status = l.Status })
                    .ToList();
                var c = AffiliateAttendanceApiController.CountDays(from, to, today, present, spans, false);
                return new SummaryRow
                {
                    Name = a.AffiliateName,
                    Code = codes.TryGetValue(a.AffiliateId, out var code) && !string.IsNullOrWhiteSpace(code) ? code! : "N/A",
                    Present = present.Count,
                    Leave = c.Leave,
                    Pending = c.PendingLeave,
                    Absent = c.Absent,
                    Hours = Math.Round(mine.Sum(l => l.TotalHoursWorked), 2)
                };
            }).OrderByDescending(r => r.Hours).ThenBy(r => r.Name).ToList();

            using var wb = new XLWorkbook();

            var ws = wb.Worksheets.Add("Summary");
            ws.Cell(1, 1).Value = "Affiliate Attendance Report";
            ws.Cell(1, 1).Style.Font.Bold = true;
            ws.Cell(1, 1).Style.Font.FontSize = 14;
            ws.Cell(2, 1).Value = $"Period: {from:dd MMM yyyy} to {to:dd MMM yyyy}   ·   Generated: {NowIst():dd MMM yyyy hh:mm tt} IST";
            ws.Cell(3, 1).Value = "Absent = days with no punch and no approved leave.";
            ws.Cell(3, 1).Style.Font.Italic = true;

            string[] head = { "S.No.", "Affiliate Name", "Code", "Days Present", "Approved Leave", "Leave Pending", "Days Absent", "Total Hours", "Avg Hrs / Day" };
            int r = 5;
            for (int i = 0; i < head.Length; i++) ws.Cell(r, i + 1).Value = head[i];
            StyleHeader(ws.Range(r, 1, r, head.Length));
            int n = 1;
            foreach (var row in summary)
            {
                r++;
                ws.Cell(r, 1).Value = n++;
                ws.Cell(r, 2).Value = row.Name;
                ws.Cell(r, 3).Value = row.Code;
                ws.Cell(r, 4).Value = row.Present;
                ws.Cell(r, 5).Value = row.Leave;
                ws.Cell(r, 6).Value = row.Pending;
                ws.Cell(r, 7).Value = row.Absent;
                ws.Cell(r, 8).Value = HoursText(row.Hours);
                ws.Cell(r, 9).Value = row.Present > 0 ? HoursText(row.Hours / row.Present) : "0h 00m";
                if (row.Absent > 0) ws.Cell(r, 7).Style.Font.FontColor = XLColor.FromHtml("#C62828");
            }
            Finish(ws, 5, r, head.Length);

            var wl = wb.Worksheets.Add("Detailed Logs");
            string[] logHead = { "Date", "Affiliate Name", "Code", "Punch In", "Punch In Location", "Punch Out", "Punch Out Location", "Hours", "Status", "Punch Out By" };
            for (int i = 0; i < logHead.Length; i++) wl.Cell(1, i + 1).Value = logHead[i];
            StyleHeader(wl.Range(1, 1, 1, logHead.Length));
            var names = affiliates.ToDictionary(a => a.AffiliateId, a => a.AffiliateName);
            int lr = 1;
            foreach (var l in logs)
            {
                lr++;
                wl.Cell(lr, 1).Value = l.AttendanceDate.Date;
                wl.Cell(lr, 1).Style.DateFormat.Format = "dd-MMM-yyyy";
                wl.Cell(lr, 2).Value = names.TryGetValue(l.AffiliateId, out var nm) ? nm : "";
                wl.Cell(lr, 3).Value = codes.TryGetValue(l.AffiliateId, out var cd) && !string.IsNullOrWhiteSpace(cd) ? cd! : "N/A";
                wl.Cell(lr, 4).Value = l.PunchInTime?.ToString("hh:mm tt") ?? "";
                wl.Cell(lr, 5).Value = l.PunchInLocation ?? "";
                wl.Cell(lr, 6).Value = l.PunchOutTime?.ToString("hh:mm tt") ?? "";
                wl.Cell(lr, 7).Value = l.PunchOutLocation ?? "";
                wl.Cell(lr, 8).Value = HoursText(l.TotalHoursWorked);
                wl.Cell(lr, 9).Value = l.Status == "CheckedIn" ? "Checked in" : "Checked out";
                wl.Cell(lr, 10).Value = l.PunchOutMode ?? "";
            }
            Finish(wl, 1, lr, logHead.Length);

            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return (ms.ToArray(), summary.Count, summary.Count(x => x.Present > 0), summary.Sum(x => x.Absent));
        }

        // ------------------------------------------------------------------
        // Performance Excel (same data as the Affiliate Performance page, no passwords)
        // ------------------------------------------------------------------

        public async Task<byte[]> PerformanceWorkbookAsync(List<long> affiliateIds)
        {
            await using var conn = Connection();
            await conn.OpenAsync();
            var rows = (await conn.QueryAsync<AffiliatePerformanceRow>(
                AffiliatePerformanceController.BaseSql + @" ORDER BY ""Name"" ASC", commandTimeout: 180)).ToList();
            if (affiliateIds.Count > 0) rows = rows.Where(x => affiliateIds.Contains(x.AffiliateId)).ToList();

            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add("Affiliate Performance");
            ws.Cell(1, 1).Value = "Affiliate Performance Report";
            ws.Cell(1, 1).Style.Font.Bold = true;
            ws.Cell(1, 1).Style.Font.FontSize = 14;
            ws.Cell(2, 1).Value = $"As on {NowIst():dd MMM yyyy hh:mm tt} IST";

            string[] head = { "S.No.", "Affiliate", "Referral Code", "Mobile", "Email", "City", "Schools", "Students (Total)", "Students (Active)",
                              "Teachers (Total)", "Teachers (Active)", "Projects (Selected)", "Family Projects", "Individual Projects", "Group PBL" };
            int r = 4;
            for (int i = 0; i < head.Length; i++) ws.Cell(r, i + 1).Value = head[i];
            StyleHeader(ws.Range(r, 1, r, head.Length));
            int n = 1;
            foreach (var x in rows)
            {
                r++;
                ws.Cell(r, 1).Value = n++;
                ws.Cell(r, 2).Value = x.Name;
                ws.Cell(r, 3).Value = x.ReferralCode;
                ws.Cell(r, 4).SetValue(x.MobileNo);
                ws.Cell(r, 5).Value = x.EmailId;
                ws.Cell(r, 6).Value = x.CityName;
                ws.Cell(r, 7).Value = x.TotalSchools;
                ws.Cell(r, 8).Value = x.TotalStudents;
                ws.Cell(r, 9).Value = x.ActiveStudents;
                ws.Cell(r, 10).Value = x.TotalTeachers;
                ws.Cell(r, 11).Value = x.ActiveTeachers;
                ws.Cell(r, 12).Value = x.TotalSelectedProjects;
                ws.Cell(r, 13).Value = x.FamilyProjects;
                ws.Cell(r, 14).Value = x.IndividualProjects;
                ws.Cell(r, 15).Value = x.GroupPbl;
            }
            if (rows.Count > 0)
            {
                r++;
                ws.Cell(r, 2).Value = "Total";
                for (int c = 7; c <= 15; c++)
                    ws.Cell(r, c).FormulaA1 = $"SUM({ws.Cell(5, c).Address}:{ws.Cell(r - 1, c).Address})";
                ws.Range(r, 1, r, head.Length).Style.Font.Bold = true;
            }
            Finish(ws, 4, r, head.Length);

            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return ms.ToArray();
        }

        // ------------------------------------------------------------------
        // Send
        // ------------------------------------------------------------------

        public async Task SendAsync(AttendanceMailSchedule s, ReportPeriod period)
        {
            var emails = ParseEmails(s.Emails, out var error);
            if (error != null) throw new InvalidOperationException(error);

            var ids = s.AffiliateIdList();
            var attendance = await AttendanceWorkbookAsync(period.From, period.To, ids);
            var files = new List<(string, byte[])>
            {
                ($"Attendance_Report_{period.From:yyyy-MM-dd}_to_{period.To:yyyy-MM-dd}.xlsx", attendance.File)
            };
            if (s.IncludePerformance)
                files.Add(($"Affiliate_Performance_{NowIst():yyyy-MM-dd}.xlsx", await PerformanceWorkbookAsync(ids)));

            string freq = s.Frequency.ToLowerInvariant();
            string subject = $"Affiliate attendance report ({freq}): {period.Label}";
            var body = new StringBuilder();
            body.Append("<div style=\"font-family:Arial,sans-serif;font-size:14px;color:#1f2937\">");
            body.Append($"<p>Dear {System.Net.WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(s.RecipientName) ? "Sir/Madam" : s.RecipientName)},</p>");
            body.Append($"<p>Please find attached the affiliate attendance report for <b>{period.Label}</b>.</p>");
            body.Append("<table style=\"border-collapse:collapse;margin:8px 0\">");
            body.Append(Row("Affiliates in the report", attendance.Affiliates.ToString()));
            body.Append(Row("Affiliates with at least one punch", attendance.Present.ToString()));
            body.Append(Row("Total absent days", attendance.Absent.ToString()));
            body.Append("</table>");
            body.Append(s.IncludePerformance
                ? "<p>The affiliate performance report (schools, students, teachers and projects as on today) is attached as well.</p>"
                : "");
            body.Append("<p style=\"color:#6b7280;font-size:12px\">This is an automatic mail from the HEM Virtues admin panel (Affiliate Attendance → Attendance Mail Trigger).</p>");
            body.Append("</div>");

            await Task.Run(() => EmailManager.SendEmailWithFiles(string.Join(",", emails), subject, body.ToString(), files));
            _logger.LogInformation("Attendance mail {Id} sent to {Emails} for {Period}", s.Id, string.Join(",", emails), period.Label);

            static string Row(string k, string v) =>
                $"<tr><td style=\"padding:4px 12px 4px 0;color:#6b7280\">{k}</td><td style=\"padding:4px 0\"><b>{v}</b></td></tr>";
        }

        // ------------------------------------------------------------------

        private static string HoursText(double hours)
        {
            if (hours <= 0) return "0h 00m";
            int totalMinutes = (int)Math.Round(hours * 60);
            return $"{totalMinutes / 60}h {totalMinutes % 60:00}m";
        }

        private static void StyleHeader(IXLRange range)
        {
            range.Style.Font.Bold = true;
            range.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8F0FE");
            range.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        }

        private static void Finish(IXLWorksheet ws, int headerRow, int lastRow, int columns)
        {
            ws.SheetView.FreezeRows(headerRow);
            if (lastRow > headerRow) ws.Range(headerRow, 1, lastRow, columns).SetAutoFilter();
            ws.Columns(1, columns).AdjustToContents(headerRow, Math.Min(lastRow, headerRow + 500));
            foreach (var col in ws.Columns(1, columns)) if (col.Width > 50) col.Width = 50;
        }
    }

    /// <summary>Checks every 5 minutes and sends the schedules that are due.</summary>
    public sealed class AttendanceMailWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<AttendanceMailWorker> _logger;

        public AttendanceMailWorker(IServiceScopeFactory scopes, ILogger<AttendanceMailWorker> logger)
        {
            _scopes = scopes;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); } catch (OperationCanceledException) { return; }

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunOnceAsync();
                }
                catch (PostgresException ex) when (ex.SqlState == "42P01")
                {
                    // schedule table not created yet (RunOnce_AttendanceMail_2026_12_29.sql)
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Attendance mail check failed");
                }

                try { await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken); } catch (OperationCanceledException) { return; }
            }
        }

        private async Task RunOnceAsync()
        {
            using var scope = _scopes.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<AttendanceMailService>();
            await using var conn = service.Connection();
            await conn.OpenAsync();

            var schedules = (await conn.QueryAsync<AttendanceMailSchedule>(
                $"SELECT {AttendanceMailColumns.Select} FROM {AttendanceMailService.Table} WHERE is_active AND NOT is_deleted")).ToList();

            var now = AttendanceMailService.NowIst();
            foreach (var s in schedules)
            {
                var period = AttendanceMailService.LastCompletedPeriod(s, now);
                if (now < period.DueAt || s.LastPeriodKey == period.Key) continue;

                // Claim the period first, so two app instances never send the same mail twice.
                int claimed = await conn.ExecuteAsync(
                    $"UPDATE {AttendanceMailService.Table} SET last_period_key = @key WHERE id = @id AND last_period_key IS DISTINCT FROM @key",
                    new { key = period.Key, id = s.Id });
                if (claimed == 0) continue;

                string status = "Sent";
                string? error = null;
                try
                {
                    await service.SendAsync(s, period);
                }
                catch (Exception ex)
                {
                    status = "Failed";
                    error = ex.Message;
                    _logger.LogError(ex, "Attendance mail {Id} failed", s.Id);
                }

                await conn.ExecuteAsync(
                    $"UPDATE {AttendanceMailService.Table} SET last_sent_on = @now, last_status = @status, last_error = @error WHERE id = @id",
                    new { now, status = $"{status} ({period.Label})", error, id = s.Id });
            }
        }
    }

    internal static class AttendanceMailColumns
    {
        public const string Select = @"id AS ""Id"", name AS ""Name"", recipient_affiliate_id AS ""RecipientAffiliateId"",
            recipient_name AS ""RecipientName"", emails AS ""Emails"", affiliate_ids AS ""AffiliateIds"", frequency AS ""Frequency"",
            week_start_day AS ""WeekStartDay"", send_hour AS ""SendHour"", include_performance AS ""IncludePerformance"",
            is_active AS ""IsActive"", last_sent_on AS ""LastSentOn"", last_period_key AS ""LastPeriodKey"",
            last_status AS ""LastStatus"", last_error AS ""LastError"", created_on AS ""CreatedOn""";
    }
}
