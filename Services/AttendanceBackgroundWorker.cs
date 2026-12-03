using HemFoundation.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HemFoundation.Services
{
    public class AttendanceBackgroundWorker : BackgroundService
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<AttendanceBackgroundWorker> _logger;

        public AttendanceBackgroundWorker(IServiceProvider serviceProvider, ILogger<AttendanceBackgroundWorker> logger)
        {
            _serviceProvider = serviceProvider;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("Attendance Auto-Checkout Background Worker started.");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using (var scope = _serviceProvider.CreateScope())
                    {
                        var dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

                        // Attendance dates are stored in IST, so "today" must be the IST date too
                        // (with UTC the midnight checkout only happened at 05:30 IST).
                        var istZone = OperatingSystem.IsWindows()
                            ? TimeZoneInfo.FindSystemTimeZoneById("India Standard Time")
                            : TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
                        var istNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, istZone);
                        var today = istNow.Date;

                        // Find all records where status is CheckedIn but date is strictly before today (meaning midnight passed)
                        var expiredAttendances = await dbContext.AffiliateAttendances
                            .Where(x => x.Status == "CheckedIn" && x.AttendanceDate < today && !x.IsDeleted)
                            .ToListAsync(stoppingToken);

                        if (expiredAttendances.Any())
                        {
                            var ids = expiredAttendances.Select(a => (long)a.Id).ToList();
                            var sessions = await dbContext.AffiliatePunchLogs
                                .Where(x => ids.Contains(x.AttendanceId) && !x.IsDeleted)
                                .ToListAsync(stoppingToken);

                            foreach (var att in expiredAttendances)
                            {
                                // Set auto punch-out time to end of that respective day (23:59:59)
                                var dayEnd = att.AttendanceDate.Date.AddHours(23).AddMinutes(59).AddSeconds(59);
                                att.PunchOutTime = dayEnd;
                                att.PunchOutLocation = "System Auto-Checkout (Midnight)";
                                att.Status = "CheckedOut";
                                att.PunchOutMode = "System"; // Tracked as system action
                                att.ModifiedDate = istNow;

                                // Close the session that was left open, and total the day from its sessions
                                // (same rule as a normal punch out), so breaks between sessions are not counted.
                                var daySessions = sessions.Where(s => s.AttendanceId == att.Id).ToList();
                                foreach (var s in daySessions.Where(s => s.PunchOutTime == null))
                                {
                                    s.PunchOutTime = dayEnd > s.PunchInTime ? dayEnd : s.PunchInTime;
                                    s.PunchOutLocation = "System Auto-Checkout (Midnight)";
                                    s.SessionHours = Math.Round((s.PunchOutTime.Value - s.PunchInTime).TotalHours, 2);
                                    s.ModifiedDate = istNow;
                                }

                                if (daySessions.Any())
                                {
                                    att.TotalHoursWorked = Math.Round(daySessions.Sum(s => s.SessionHours), 2);
                                }
                                else if (att.PunchInTime.HasValue)
                                {
                                    var diff = att.PunchOutTime.Value - att.PunchInTime.Value;
                                    att.TotalHoursWorked = Math.Round(diff.TotalHours, 2);
                                }
                            }

                            await dbContext.SaveChangesAsync(stoppingToken);
                            _logger.LogInformation($"Auto-checked out {expiredAttendances.Count} expired attendance records.");
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error occurred while executing attendance auto-checkout worker.");
                }

                // Run check every 10 minutes (cheap query; closes yesterday's open shifts soon after midnight IST)
                await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken);
            }
        }
    }
}