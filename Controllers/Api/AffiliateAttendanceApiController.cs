using HemFoundation.Data;
using HemFoundation.Models.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace HemFoundation.Controllers.Api
{
    [Authorize]
    [Route("api/affiliate-attendance")]
    [ApiController]
    public class AffiliateAttendanceApiController : ControllerBase
    {
        private readonly ApplicationDbContext _context;

        public AffiliateAttendanceApiController(ApplicationDbContext context)
        {
            _context = context;
        }

        private static DateTime GetIstTime()
        {
            TimeZoneInfo istZone = OperatingSystem.IsWindows()
                ? TimeZoneInfo.FindSystemTimeZoneById("India Standard Time")
                : TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, istZone);
        }

        private async Task<long> GetCurrentAffiliateIdAsync()
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId)) return 0;

            var affiliate = await _context.Users.FirstOrDefaultAsync(a => a.AspNetUserID == userId);
            return affiliate?.UserID ?? 0;
        }
        [HttpGet("status")]
        public async Task<IActionResult> GetStatus()
        {
            long affId = await GetCurrentAffiliateIdAsync();
            if (affId == 0) return Unauthorized(new { success = false, message = "Affiliate not found." });

            var istNow = GetIstTime();
            var todayIST = istNow.Date;

            var attendance = await _context.AffiliateAttendances
                .FirstOrDefaultAsync(x => x.AffiliateId == affId && x.AttendanceDate == todayIST && !x.IsDeleted);

            var lastRecord = await _context.AffiliateAttendances
                .Where(x => x.AffiliateId == affId && !x.IsDeleted)
                .OrderByDescending(x => x.Id)
                .FirstOrDefaultAsync();

            bool isCheckedIn = attendance != null && attendance.Status == "CheckedIn";

            // Today's sessions: closed hours + running session, so the widget can show a live timer.
            double closedHours = 0;
            long activeSessionSeconds = 0;
            int sessionCount = 0;
            DateTime? activeSessionIn = null;
            string? activeSessionLocation = null;
            if (attendance != null)
            {
                var sessions = await _context.AffiliatePunchLogs
                    .AsNoTracking()
                    .Where(x => x.AttendanceId == attendance.Id && !x.IsDeleted)
                    .Select(x => new { x.PunchInTime, x.PunchInLocation, x.PunchOutTime, x.SessionHours })
                    .ToListAsync();
                sessionCount = sessions.Count;
                closedHours = sessions.Where(s => s.PunchOutTime != null).Sum(s => s.SessionHours);
                if (isCheckedIn)
                {
                    var open = sessions.Where(s => s.PunchOutTime == null).OrderByDescending(s => s.PunchInTime).FirstOrDefault();
                    var since = open?.PunchInTime ?? attendance.PunchInTime;
                    activeSessionIn = since;
                    activeSessionLocation = open?.PunchInLocation ?? attendance.PunchInLocation;
                    if (since.HasValue && istNow > since.Value)
                        activeSessionSeconds = (long)(istNow - since.Value).TotalSeconds;
                }
            }

            return Ok(new
            {
                success = true,
                isCheckedIn = isCheckedIn,
                todayRecord = attendance,
                lastRecord = lastRecord,
                serverTime = istNow,
                sessionCount,
                activeSessionIn,
                activeSessionLocation,
                todayClosedSeconds = (long)Math.Round(closedHours * 3600),
                activeSessionSeconds
            });
        }

        [HttpPost("punch")]
        public async Task<IActionResult> Punch([FromBody] PunchModel model)
        {
            long affId = await GetCurrentAffiliateIdAsync();
            if (affId == 0) return Unauthorized(new { success = false, message = "Affiliate not found." });

            var istNow = GetIstTime();
            var todayIST = istNow.Date;

            var attendance = await _context.AffiliateAttendances
                .FirstOrDefaultAsync(x => x.AffiliateId == affId && x.AttendanceDate == todayIST && !x.IsDeleted);

            if (model == null || (model.Action != "In" && model.Action != "Out"))
                return BadRequest(new { success = false, message = "Invalid punch action." });

            model.Location = string.IsNullOrWhiteSpace(model.Location) ? null : model.Location.Trim();
            if (model.Location != null && model.Location.Length > 250) model.Location = model.Location.Substring(0, 250);

            try
            {
                if (model.Action == "In")
                {
                    // Double click / second tab: already punched in, do not open a second session.
                    if (attendance != null && attendance.Status == "CheckedIn")
                    {
                        return Ok(new { success = true, alreadyDone = true, message = "You are already punched in.", record = attendance });
                    }

                    if (attendance == null)
                    {
                        attendance = new AffiliateAttendance
                        {
                            AffiliateId = affId,
                            AttendanceDate = todayIST,
                            PunchInTime = istNow, 
                            PunchInLocation = model.Location ?? "Current Location",
                            Status = "CheckedIn",
                            PunchOutMode = "User",
                            TotalHoursWorked = 0,
                            CreatedDate = istNow
                        };
                        _context.AffiliateAttendances.Add(attendance);
                        await _context.SaveChangesAsync();
                    }
                    else
                    {
                        attendance.Status = "CheckedIn";
                        attendance.ModifiedDate = istNow;
                        await _context.SaveChangesAsync();
                    }

                    var punchLog = new AffiliatePunchLog
                    {
                        AffiliateId = affId,
                        AttendanceId = attendance.Id,
                        PunchInTime = istNow,
                        PunchInLocation = model.Location ?? "Current Location",
                        CreatedDate = istNow
                    };
                    _context.AffiliatePunchLogs.Add(punchLog);
                }
                else if (model.Action == "Out")
                {
                    if (attendance == null || attendance.Status == "CheckedOut")
                    {
                        return BadRequest(new { success = false, message = "Aap abhi punched in nahi hain." });
                    }

                    var activeLog = await _context.AffiliatePunchLogs
                        .Where(x => x.AffiliateId == affId && x.AttendanceId == attendance.Id && x.PunchOutTime == null && !x.IsDeleted)
                        .OrderByDescending(x => x.Id)
                        .FirstOrDefaultAsync();

                    if (activeLog != null)
                    {
                        activeLog.PunchOutTime = istNow;
                        activeLog.PunchOutLocation = model.Location ?? "Current Location";
                        var sessionDiff = activeLog.PunchOutTime.Value - activeLog.PunchInTime;
                        activeLog.SessionHours = Math.Round(sessionDiff.TotalHours, 2);
                        activeLog.ModifiedDate = istNow;
                    }

                    attendance.PunchOutTime = istNow; 
                    attendance.PunchOutLocation = model.Location ?? "Current Location";
                    attendance.Status = "CheckedOut";
                    attendance.PunchOutMode = "User";
                    attendance.ModifiedDate = istNow;

                    var allSessions = await _context.AffiliatePunchLogs
                        .Where(x => x.AttendanceId == attendance.Id && !x.IsDeleted)
                        .ToListAsync();

                    attendance.TotalHoursWorked = Math.Round(allSessions.Sum(s => s.SessionHours), 2);
                }

                await _context.SaveChangesAsync();
                return Ok(new { success = true, record = attendance });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = "Database error: " + ex.Message });
            }
        }
        //[HttpGet("status")]
        //public async Task<IActionResult> GetStatus()
        //{
        //    long affId = await GetCurrentAffiliateIdAsync();
        //    if (affId == 0) return Unauthorized(new { success = false, message = "Affiliate not found." });

        //    var istNow = GetIstTime();
        //    var todayIST = istNow.Date;

        //    var attendance = await _context.AffiliateAttendances
        //        .FirstOrDefaultAsync(x => x.AffiliateId == affId && x.AttendanceDate == todayIST && !x.IsDeleted);

        //    var lastRecord = await _context.AffiliateAttendances
        //        .Where(x => x.AffiliateId == affId && !x.IsDeleted)
        //        .OrderByDescending(x => x.Id)
        //        .FirstOrDefaultAsync();

        //    return Ok(new
        //    {
        //        success = true,
        //        isCheckedIn = attendance != null && attendance.Status == "CheckedIn",
        //        todayRecord = attendance,
        //        lastRecord = lastRecord
        //    });
        //}

        //[HttpPost("punch")]
        //public async Task<IActionResult> Punch([FromBody] PunchModel model)
        //{
        //    long affId = await GetCurrentAffiliateIdAsync();
        //    if (affId == 0) return Unauthorized(new { success = false, message = "Affiliate not found." });

        //    var istNow = GetIstTime();
        //    var todayIST = istNow.Date;

        //    var attendance = await _context.AffiliateAttendances
        //        .FirstOrDefaultAsync(x => x.AffiliateId == affId && x.AttendanceDate == todayIST && !x.IsDeleted);

        //    // Strict Rule: Ek din me ek hi attendance cycle (In + Out) allow hogi
        //    if (attendance != null && attendance.Status == "CheckedOut" && attendance.PunchOutTime != null)
        //    {
        //        return BadRequest(new { success = false, message = "Aapki aaj ki attendance pehle hi complete ho chuki hai. Ab aap dobara punch in nahi kar sakte." });
        //    }

        //    if (model.Action == "In")
        //    {
        //        if (attendance != null && attendance.Status == "CheckedIn")
        //        {
        //            return BadRequest(new { success = false, message = "Aap pehle se hi punched in hain." });
        //        }

        //        if (attendance == null)
        //        {
        //            attendance = new AffiliateAttendance
        //            {
        //                AffiliateId = affId,
        //                AttendanceDate = todayIST,
        //                PunchInTime = istNow,
        //                PunchInLocation = model.Location ?? "Current Location",
        //                Status = "CheckedIn",
        //                PunchOutMode = "User",
        //                CreatedDate = istNow
        //            };
        //            _context.AffiliateAttendances.Add(attendance);
        //        }
        //    }
        //    else if (model.Action == "Out")
        //    {
        //        if (attendance == null || attendance.Status == "CheckedOut")
        //        {
        //            return BadRequest(new { success = false, message = "Aap abhi punched in nahi hain." });
        //        }

        //        attendance.PunchOutTime = istNow;
        //        attendance.PunchOutLocation = model.Location ?? "Current Location";
        //        attendance.Status = "CheckedOut";
        //        attendance.PunchOutMode = "User";
        //        attendance.ModifiedDate = istNow;

        //        if (attendance.PunchInTime.HasValue)
        //        {
        //            var diff = attendance.PunchOutTime.Value - attendance.PunchInTime.Value;
        //            attendance.TotalHoursWorked = Math.Round(diff.TotalHours, 2);
        //        }
        //    }

        //    await _context.SaveChangesAsync();
        //    return Ok(new { success = true, record = attendance });
        //}

        [HttpGet("history")]
        public async Task<IActionResult> GetHistory([FromQuery] int? month, [FromQuery] int? year, [FromQuery] DateTime? fromDate, [FromQuery] DateTime? toDate)
        {
            long affId = await GetCurrentAffiliateIdAsync();
            if (affId == 0) return Unauthorized(new { success = false, message = "Affiliate not found." });

            var query = _context.AffiliateAttendances
                .Where(x => x.AffiliateId == affId && !x.IsDeleted);

            // Date Range Filter
            if (fromDate.HasValue)
                query = query.Where(x => x.AttendanceDate >= fromDate.Value.Date);

            if (toDate.HasValue)
                query = query.Where(x => x.AttendanceDate <= toDate.Value.Date);

            // Month and Year Filter
            if (month.HasValue && month > 0)
                query = query.Where(x => x.AttendanceDate.Month == month.Value);

            if (year.HasValue && year > 0)
                query = query.Where(x => x.AttendanceDate.Year == year.Value);

            var list = await query.OrderByDescending(x => x.AttendanceDate).ToListAsync();

            return Ok(new { success = true, data = list });
        }

        [HttpGet("leave/history")]
        public async Task<IActionResult> GetLeaveHistory()
        {
            long affId = await GetCurrentAffiliateIdAsync();

            if (affId == 0)
            {
                return Unauthorized(new
                {
                    success = false,
                    message = "Affiliate not found."
                });
            }

            var leaves = await _context.AffiliateLeaves
                .AsNoTracking()
                .Where(x =>
                    x.AffiliateId == affId &&
                    !x.IsDeleted)
                .OrderByDescending(x => x.CreatedDate)
                .Select(x => new
                {
                    id = x.Id,
                    fromDate = x.FromDate,
                    toDate = x.ToDate,
                    reason = x.Reason,
                    status = x.Status,
                    adminRemarks = x.AdminRemarks,
                    createdDate = x.CreatedDate,
                    actionDate = x.ActionDate
                })
                .ToListAsync();

            return Ok(new
            {
                success = true,
                data = leaves
            });
        }
        

        [HttpPost("leave/apply")]
        public async Task<IActionResult> ApplyLeave(
            [FromBody] LeaveApplyModel model)
        {
            long affId = await GetCurrentAffiliateIdAsync();

            if (affId == 0)
            {
                return Unauthorized(new
                {
                    success = false,
                    message = "Affiliate not found."
                });
            }

            if (model == null)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Invalid request data."
                });
            }

            if (model.FromDate.Date < GetIstTime().Date)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "From Date cannot be before today."
                });
            }

            if (model.ToDate.Date < model.FromDate.Date)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "To Date cannot be before From Date."
                });
            }

            if (string.IsNullOrWhiteSpace(model.Reason))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Please enter reason for leave."
                });
            }


            // ------------------------------------------------------------
            // Check overlapping leave
            // ------------------------------------------------------------

            var overlappingLeave =
                await _context.AffiliateLeaves
                    .AsNoTracking()
                    .AnyAsync(x =>
                        x.AffiliateId == affId &&
                        !x.IsDeleted &&
                        x.Status != "Rejected" &&
                        x.FromDate.Date <= model.ToDate.Date &&
                        x.ToDate.Date >= model.FromDate.Date);

            if (overlappingLeave)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "A leave request already exists for the selected date range."
                });
            }


            // ------------------------------------------------------------
            // Create Leave
            // ------------------------------------------------------------

            var now = GetIstTime();

            var leave = new AffiliateLeave
            {
                AffiliateId = affId,
                FromDate = model.FromDate.Date,
                ToDate = model.ToDate.Date,
                Reason = model.Reason.Trim(),
                Status = "Pending",
                AdminRemarks = null,
                CreatedDate = now,
                ModifiedDate = now,
                ActionDate = null,
                IsDeleted = false
            };


            _context.AffiliateLeaves.Add(leave);

            await _context.SaveChangesAsync();


            return Ok(new
            {
                success = true,
                message = "Leave application submitted successfully.",
                data = new
                {
                    id = leave.Id,
                    fromDate = leave.FromDate,
                    toDate = leave.ToDate,
                    reason = leave.Reason,
                    status = leave.Status,
                    createdDate = leave.CreatedDate
                }
            });
        }
        #region ADMIN ATTENDANCE ENDPOINTS

        // Admin endpoints: the JWT alone is not enough (an affiliate also has one),
        // the caller must have an admin session, same as the admin pages that use them.
        private bool IsAdminSession() =>
            HttpContext.Session.GetString("IsAdminLoggedIn") == "true"
            && !string.IsNullOrEmpty(HttpContext.Session.GetString("AdminId")); // portal users (affiliates) never have AdminId
        private IActionResult AdminOnly() => StatusCode(403, new { success = false, message = "Admin access required. Please log in again as admin." });

        private static DateTime GetIstTimeForAdmin()
        {
            TimeZoneInfo istZone = OperatingSystem.IsWindows()
                ? TimeZoneInfo.FindSystemTimeZoneById("India Standard Time")
                : TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, istZone);
        }


        // ============================================================
        // ADMIN - AFFILIATE DROPDOWN
        // ============================================================
        [HttpGet("admin/affiliates-list")]
        public async Task<IActionResult> GetAffiliatesList()
        {
            if (!IsAdminSession()) return AdminOnly();

            var list = await _context.View_HF_Affiliate
                .AsNoTracking()
                .Where(x => x.SchoolCount >= 5)
                .Where(x => _context.ActiveUserIds().Contains(x.InstituteID))   // inactive affiliates are not listed
                .Select(x => new
                {
                    AffiliateId = (long)x.InstituteID,
                    AffiliateName =
                        ((x.FirstName ?? "") + " " + (x.LastName ?? "")).Trim()
                })
                .Where(x => x.AffiliateId > 0)
                .Distinct()
                .OrderBy(x => x.AffiliateName)
                .ToListAsync();

            return Ok(new
            {
                success = true,
                data = list
            });
        }


        // ============================================================
        // ADMIN - DASHBOARD STATS
        // ============================================================
        [HttpGet("admin/dashboard-stats")]
        public async Task<IActionResult> GetAdminDashboardStats(
            [FromQuery] DateTime? filterDate)
        {
            if (!IsAdminSession()) return AdminOnly();

            var targetDate = filterDate?.Date ?? GetIstTimeForAdmin().Date;

            var affiliateIds = await _context.View_HF_Affiliate
                .AsNoTracking()
                .Where(x => x.SchoolCount >= 5)
                .Select(x => (long)x.InstituteID)
                .Distinct()
                .ToListAsync();

            var totalAffiliates = affiliateIds.Count;

            var presentCount = await _context.AffiliateAttendances
                .AsNoTracking()
                .Where(a =>
                    a.AttendanceDate == targetDate &&
                    !a.IsDeleted &&
                    affiliateIds.Contains(a.AffiliateId))
                .Select(a => a.AffiliateId)
                .Distinct()
                .CountAsync();

            var absentCount = totalAffiliates - presentCount;

            return Ok(new
            {
                success = true,
                targetDate = targetDate.ToString("yyyy-MM-dd"),
                totalAffiliates = totalAffiliates,
                present = presentCount,
                absent = absentCount < 0 ? 0 : absentCount
            });
        }


        // ============================================================
        // ADMIN - ATTENDANCE LOGS
        // ============================================================
        [HttpGet("admin/logs")]
        public async Task<IActionResult> GetAdminAttendanceLogs(
            [FromQuery] DateTime? fromDate,
            [FromQuery] DateTime? toDate,
            [FromQuery] long? affiliateId)
        {
            if (!IsAdminSession()) return AdminOnly();

            // --------------------------------------------------------
            // 1. Affiliate master list
            // --------------------------------------------------------
            var affiliateQuery = _context.View_HF_Affiliate
                .AsNoTracking()
                .Where(x => x.SchoolCount >= 5);

            if (affiliateId.HasValue && affiliateId.Value > 0)
            {
                affiliateQuery = affiliateQuery
                    .Where(x => (long)x.InstituteID == affiliateId.Value);
            }

            var affiliates = await affiliateQuery
                .Select(x => new
                {
                    AffiliateId = (long)x.InstituteID,

                    AffiliateName =
                        ((x.FirstName ?? "") + " " + (x.LastName ?? "")).Trim()
                })
                .Where(x => x.AffiliateId > 0)
                .Distinct()
                .OrderBy(x => x.AffiliateName)
                .ToListAsync();


            // --------------------------------------------------------
            // 2. Attendance query
            // --------------------------------------------------------
            var query = _context.AffiliateAttendances
                .AsNoTracking()
                .Where(a => !a.IsDeleted);


            int totalDaysInRange = 0;

            if (fromDate.HasValue && toDate.HasValue)
            {
                var from = fromDate.Value.Date;
                var to = toDate.Value.Date;

                query = query.Where(x =>
                    x.AttendanceDate >= from &&
                    x.AttendanceDate <= to);

                totalDaysInRange =
                    (int)(to - from).TotalDays + 1;
            }
            else if (fromDate.HasValue)
            {
                var from = fromDate.Value.Date;

                query = query.Where(x =>
                    x.AttendanceDate >= from);
            }
            else if (toDate.HasValue)
            {
                var to = toDate.Value.Date;

                query = query.Where(x =>
                    x.AttendanceDate <= to);
            }


            if (affiliateId.HasValue && affiliateId.Value > 0)
            {
                query = query.Where(x =>
                    x.AffiliateId == affiliateId.Value);
            }


            // --------------------------------------------------------
            // 3. Attendance logs
            // --------------------------------------------------------
            var attendanceLogs = await query
                .Select(att => new
                {
                    att.Id,
                    att.AffiliateId,
                    att.AttendanceDate,
                    att.PunchInTime,
                    att.PunchOutTime,
                    att.PunchInLocation,
                    att.PunchOutLocation,
                    att.TotalHoursWorked,
                    att.Status,
                    att.PunchOutMode
                })
                .OrderByDescending(x => x.AttendanceDate)
                .ThenByDescending(x => x.PunchInTime)
                .ToListAsync();


            // --------------------------------------------------------
            // 4. Attach affiliate name + code
            // --------------------------------------------------------
            var userIds = attendanceLogs
     .Select(x => x.AffiliateId)
     .Distinct()
     .Where(x => x <= int.MaxValue)
     .Select(x => (int)x)
     .ToList();

            var users = await _context.Users
                .AsNoTracking()
                .Where(u => userIds.Contains(u.UserID))
                .Select(u => new
                {
                    u.UserID,
                    u.FirstName,
                    u.LastName,
                    u.UserCode
                })
                .ToListAsync();


            var userDictionary = users.ToDictionary(
     x => (long)x.UserID,
     x => new
     {
         Name = $"{x.FirstName} {x.LastName}".Trim(),
         Code = x.UserCode
     });


            // --------------------------------------------------------
            // 5. Detailed logs with names
            // --------------------------------------------------------
            var logs = attendanceLogs
                .Select(att =>
                {
                    userDictionary.TryGetValue(
                        att.AffiliateId,
                        out var user);

                    return new
                    {
                        att.Id,
                        att.AffiliateId,

                        AffiliateName =
                            user?.Name ?? "Unknown Affiliate",

                        UserCode =
                            user?.Code ?? "N/A",

                        att.AttendanceDate,
                        att.PunchInTime,
                        att.PunchOutTime,
                        att.PunchInLocation,
                        att.PunchOutLocation,
                        att.TotalHoursWorked,
                        att.Status,
                        att.PunchOutMode
                    };
                })
                .ToList();


            // --------------------------------------------------------
            // 6. Summary
            // --------------------------------------------------------
            // Approved / pending leaves of these affiliates in the range, so leave days are not shown as absent
            var todayIst = GetIstTimeForAdmin().Date;
            var rangeFrom = fromDate?.Date;
            var rangeTo = toDate?.Date;
            var affIdsForLeave = affiliates.Select(a => a.AffiliateId).ToList();
            var rangeLeaves = (rangeFrom.HasValue && rangeTo.HasValue && rangeTo >= rangeFrom)
                ? await _context.AffiliateLeaves.AsNoTracking()
                    .Where(x => !x.IsDeleted && x.Status != "Rejected" && affIdsForLeave.Contains(x.AffiliateId)
                                && x.FromDate <= rangeTo.Value && x.ToDate >= rangeFrom.Value)
                    .Select(x => new { x.AffiliateId, x.FromDate, x.ToDate, x.Status })
                    .ToListAsync()
                : new();

            var affiliateWiseSummary = affiliates
                .Select(affiliate =>
                {
                    var userLogs = logs
                        .Where(l =>
                            l.AffiliateId == affiliate.AffiliateId)
                        .ToList();

                    var presentSet = userLogs.Select(x => x.AttendanceDate.Date).ToHashSet();
                    int presentDays = presentSet.Count;
                    int leaveDays = 0, pendingDays = 0, absentDays = 0;

                    if (totalDaysInRange > 0 && rangeFrom.HasValue && rangeTo.HasValue)
                    {
                        var spans = rangeLeaves
                            .Where(l => l.AffiliateId == affiliate.AffiliateId)
                            .Select(l => new LeaveSpan { FromDate = l.FromDate, ToDate = l.ToDate, Status = l.Status })
                            .ToList();
                        var c = CountDays(rangeFrom.Value, rangeTo.Value, todayIst, presentSet, spans, false);
                        leaveDays = c.Leave;
                        pendingDays = c.PendingLeave;
                        absentDays = c.Absent;
                    }

                    var matchedUser = users
                        .FirstOrDefault(u =>
                            u.UserID == affiliate.AffiliateId);

                    return new
                    {
                        AffiliateId = affiliate.AffiliateId,

                        AffiliateName =
                            !string.IsNullOrWhiteSpace(affiliate.AffiliateName)
                                ? affiliate.AffiliateName
                                : "Unknown Affiliate",

                        UserCode =
                            matchedUser?.UserCode ?? "N/A",

                        TotalDaysPresent = presentDays,

                        TotalDaysLeave = leaveDays,

                        TotalDaysPendingLeave = pendingDays,

                        TotalDaysAbsent = absentDays,

                        TotalHours = Math.Round(
                            userLogs.Sum(x =>
                                x.TotalHoursWorked),
                            2),

                        AvgHours = presentDays > 0
                            ? Math.Round(userLogs.Sum(x => x.TotalHoursWorked) / presentDays, 2)
                            : 0
                    };
                })
                .OrderByDescending(x => x.TotalHours)
                .ToList();


            return Ok(new
            {
                success = true,
                detailedLogs = logs,
                summary = affiliateWiseSummary
            });
        }

        #endregion

        // ============================================================
        // AFFILIATE - DAY STATUS HELPERS (shared by my-summary and my-attendance)
        // ============================================================
        internal sealed class LeaveSpan
        {
            public long Id { get; set; }
            public DateTime FromDate { get; set; }
            public DateTime ToDate { get; set; }
            public string Status { get; set; } = "Pending";
            public string Reason { get; set; } = "";
            public string? AdminRemarks { get; set; }
            public DateTime CreatedDate { get; set; }
        }

        internal sealed class DayCounts
        {
            public int ElapsedDays, Present, Leave, PendingLeave, Absent, Upcoming, UpcomingLeave;
            public List<object> Days { get; } = new();
        }

        // Present = any punch that day. Approved leave counts only on days without a punch.
        // Today is not "Absent" until it is over; days after today are "Upcoming", never absent.
        internal static DayCounts CountDays(DateTime start, DateTime end, DateTime today, HashSet<DateTime> presentDates, List<LeaveSpan> leaves, bool withDays)
        {
            var c = new DayCounts();
            for (var d = start; d <= end; d = d.AddDays(1))
            {
                bool present = presentDates.Contains(d);
                bool approved = leaves.Any(l => l.Status == "Approved" && l.FromDate.Date <= d && l.ToDate.Date >= d);
                bool pending = !approved && leaves.Any(l => l.Status == "Pending" && l.FromDate.Date <= d && l.ToDate.Date >= d);
                string status;
                if (present) status = "Present";
                else if (approved) status = "Leave";
                else if (pending) status = "LeavePending";
                else if (d > today) status = "Upcoming";
                else if (d == today) status = "Today";
                else status = "Absent";

                if (d <= today && status != "Today") c.ElapsedDays++;
                switch (status)
                {
                    case "Present": c.Present++; break;
                    case "Leave": if (d <= today) c.Leave++; else { c.Upcoming++; c.UpcomingLeave++; } break;
                    case "LeavePending": if (d <= today) c.PendingLeave++; else c.Upcoming++; break;
                    case "Absent": c.Absent++; break;
                    case "Upcoming": c.Upcoming++; break;
                }
                if (withDays) c.Days.Add(new { date = d.ToString("yyyy-MM-dd"), status, isSunday = d.DayOfWeek == DayOfWeek.Sunday });
            }
            return c;
        }

        private async Task<List<LeaveSpan>> LoadLeavesAsync(long affId, DateTime start, DateTime end)
        {
            return await _context.AffiliateLeaves
                .AsNoTracking()
                .Where(x => x.AffiliateId == affId && !x.IsDeleted && x.FromDate <= end && x.ToDate >= start)
                .OrderByDescending(x => x.FromDate)
                .Select(x => new LeaveSpan
                {
                    Id = x.Id,
                    FromDate = x.FromDate,
                    ToDate = x.ToDate,
                    Status = x.Status,
                    Reason = x.Reason,
                    AdminRemarks = x.AdminRemarks,
                    CreatedDate = x.CreatedDate
                })
                .ToListAsync();
        }

        private (DateTime start, DateTime end, string? error) ResolveRange(DateTime? fromDate, DateTime? toDate, DateTime today)
        {
            var start = fromDate?.Date ?? new DateTime(today.Year, today.Month, 1);
            var end = toDate?.Date ?? new DateTime(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month));
            if (end < start) return (start, end, "To Date cannot be before From Date.");
            if ((end - start).TotalDays > 366) return (start, end, "Please select a range of one year or less.");
            return (start, end, null);
        }

        [HttpGet("my-summary")]
        public async Task<IActionResult> GetMySummary([FromQuery] DateTime? fromDate, [FromQuery] DateTime? toDate)
        {
            long affId = await GetCurrentAffiliateIdAsync();
            if (affId == 0) return Unauthorized(new { success = false, message = "Affiliate not found." });

            var today = GetIstTime().Date;
            var (start, end, error) = ResolveRange(fromDate, toDate, today);
            if (error != null) return BadRequest(new { success = false, message = error });

            var records = await _context.AffiliateAttendances
                .AsNoTracking()
                .Where(x => x.AffiliateId == affId && !x.IsDeleted && x.AttendanceDate >= start && x.AttendanceDate <= end)
                .Select(x => new { x.AttendanceDate, x.TotalHoursWorked })
                .ToListAsync();

            var leaves = await LoadLeavesAsync(affId, start, end);
            var counts = CountDays(start, end, today, records.Select(r => r.AttendanceDate.Date).ToHashSet(), leaves, false);

            var affiliate = await _context.Users.AsNoTracking().FirstOrDefaultAsync(a => a.UserID == affId);
            string affName = affiliate != null ? $"{affiliate.FirstName} {affiliate.LastName}".Trim() : "Affiliate";
            string affCode = affiliate?.UserCode ?? affId.ToString();

            double totalHours = Math.Round(records.Sum(r => r.TotalHoursWorked), 2);
            return Ok(new
            {
                success = true,
                totalDays = counts.ElapsedDays,
                presentCount = counts.Present,
                leaveCount = counts.Leave,
                absentCount = counts.Absent,
                pendingLeaveCount = counts.PendingLeave,
                totalHours,
                attendancePercent = counts.ElapsedDays > 0 ? Math.Round((counts.Present + counts.Leave) * 100.0 / counts.ElapsedDays, 1) : 0,
                affiliateName = affName,
                affiliateCode = affCode
            });
        }

        // ============================================================
        // AFFILIATE - FULL ATTENDANCE VIEW FOR A DATE RANGE (one call:
        // day calendar, punch records with all sessions, leaves, summary)
        // ============================================================
        [HttpGet("my-attendance")]
        public async Task<IActionResult> GetMyAttendance([FromQuery] DateTime? fromDate, [FromQuery] DateTime? toDate)
        {
            long affId = await GetCurrentAffiliateIdAsync();
            if (affId == 0) return Unauthorized(new { success = false, message = "Affiliate not found." });

            var istNow = GetIstTime();
            var today = istNow.Date;
            var (start, end, error) = ResolveRange(fromDate, toDate, today);
            if (error != null) return BadRequest(new { success = false, message = error });

            var records = await _context.AffiliateAttendances
                .AsNoTracking()
                .Where(x => x.AffiliateId == affId && !x.IsDeleted && x.AttendanceDate >= start && x.AttendanceDate <= end)
                .OrderByDescending(x => x.AttendanceDate)
                .Select(x => new
                {
                    x.Id,
                    x.AttendanceDate,
                    x.PunchInTime,
                    x.PunchInLocation,
                    x.PunchOutTime,
                    x.PunchOutLocation,
                    x.Status,
                    x.PunchOutMode,
                    x.TotalHoursWorked
                })
                .ToListAsync();

            var ids = records.Select(r => (long)r.Id).ToList();
            var sessions = ids.Count == 0
                ? new List<AffiliatePunchLog>()
                : await _context.AffiliatePunchLogs
                    .AsNoTracking()
                    .Where(x => ids.Contains(x.AttendanceId) && !x.IsDeleted)
                    .OrderBy(x => x.PunchInTime)
                    .ToListAsync();
            var byAttendance = sessions.GroupBy(s => s.AttendanceId).ToDictionary(g => g.Key, g => g.ToList());

            var leaves = await LoadLeavesAsync(affId, start, end);
            var counts = CountDays(start, end, today, records.Select(r => r.AttendanceDate.Date).ToHashSet(), leaves, true);
            double totalHours = Math.Round(records.Sum(r => r.TotalHoursWorked), 2);

            var data = records.Select(r =>
            {
                byAttendance.TryGetValue(r.Id, out var list);
                list ??= new List<AffiliatePunchLog>();
                return new
                {
                    r.Id,
                    r.AttendanceDate,
                    r.PunchInTime,
                    r.PunchInLocation,
                    // Last punch out of the day (the daily row keeps it), null while a session is open
                    PunchOutTime = r.Status == "CheckedIn" ? null : r.PunchOutTime,
                    PunchOutLocation = r.Status == "CheckedIn" ? null : r.PunchOutLocation,
                    r.Status,
                    r.PunchOutMode,
                    r.TotalHoursWorked,
                    Sessions = list.Select(s => new
                    {
                        s.PunchInTime,
                        s.PunchInLocation,
                        s.PunchOutTime,
                        s.PunchOutLocation,
                        s.SessionHours
                    })
                };
            }).ToList();

            var me = await _context.Users.AsNoTracking()
                .Where(a => a.UserID == affId)
                .Select(a => new { a.FirstName, a.LastName, a.UserCode })
                .FirstOrDefaultAsync();

            return Ok(new
            {
                success = true,
                affiliateName = me != null ? $"{me.FirstName} {me.LastName}".Trim() : "Affiliate",
                affiliateCode = me?.UserCode ?? affId.ToString(),
                fromDate = start.ToString("yyyy-MM-dd"),
                toDate = end.ToString("yyyy-MM-dd"),
                today = today.ToString("yyyy-MM-dd"),
                summary = new
                {
                    elapsedDays = counts.ElapsedDays,
                    present = counts.Present,
                    leave = counts.Leave,
                    pendingLeave = counts.PendingLeave,
                    absent = counts.Absent,
                    upcomingLeaveDays = counts.UpcomingLeave,
                    totalHours,
                    avgHours = counts.Present > 0 ? Math.Round(totalHours / counts.Present, 2) : 0,
                    attendancePercent = counts.ElapsedDays > 0 ? Math.Round((counts.Present + counts.Leave) * 100.0 / counts.ElapsedDays, 1) : 0
                },
                days = counts.Days,
                records = data,
                leaves = leaves.Select(l => new
                {
                    id = l.Id,
                    fromDate = l.FromDate,
                    toDate = l.ToDate,
                    status = l.Status,
                    reason = l.Reason,
                    adminRemarks = l.AdminRemarks,
                    createdDate = l.CreatedDate,
                    days = (int)(l.ToDate.Date - l.FromDate.Date).TotalDays + 1
                })
            });
        }


        // ============================================================
        // ADMIN - DAY-WISE & MULTIPLE PUNCH LOGS DETAIL
        // ============================================================
        [HttpGet("admin/daywise-logs")]
        public async Task<IActionResult> GetAdminDayWiseLogs(
            [FromQuery] DateTime? fromDate,
            [FromQuery] DateTime? toDate,
            [FromQuery] long? affiliateId)
        {
            if (!IsAdminSession()) return AdminOnly();

            var query = from p in _context.AffiliatePunchLogs.AsNoTracking()
                        join a in _context.AffiliateAttendances.AsNoTracking() on p.AttendanceId equals a.Id
                        where !p.IsDeleted && !a.IsDeleted
                        select new
                        {
                            p.Id,
                            p.AffiliateId,
                            AttendanceDate = a.AttendanceDate,
                            p.PunchInTime,
                            p.PunchOutTime,
                            p.PunchInLocation,
                            p.PunchOutLocation,
                            p.SessionHours
                        };

            if (fromDate.HasValue)
            {
                query = query.Where(x => x.AttendanceDate >= fromDate.Value.Date);
            }

            if (toDate.HasValue)
            {
                query = query.Where(x => x.AttendanceDate <= toDate.Value.Date);
            }

            if (affiliateId.HasValue && affiliateId.Value > 0)
            {
                query = query.Where(x => x.AffiliateId == affiliateId.Value);
            }

            var punchLogs = await query
                .OrderByDescending(x => x.AttendanceDate)
                .ThenByDescending(x => x.Id)
                .ToListAsync();

            // Affiliate names map karne ke liye
            var userIds = punchLogs.Select(x => x.AffiliateId).Distinct().Select(x => (int)x).ToList();
            var users = await _context.Users
                .AsNoTracking()
                .Where(u => userIds.Contains(u.UserID))
                .Select(u => new { u.UserID, u.FirstName, u.LastName, u.UserCode })
                .ToListAsync();

            var userDict = users.ToDictionary(
                u => (long)u.UserID,
                u => new { Name = $"{u.FirstName} {u.LastName}".Trim(), Code = u.UserCode ?? "N/A" }
            );

            var result = punchLogs.Select(p =>
            {
                userDict.TryGetValue(p.AffiliateId, out var user);
                return new
                {
                    p.Id,
                    p.AffiliateId,
                    AffiliateName = user?.Name ?? "Unknown",
                    UserCode = user?.Code ?? "N/A",
                    p.AttendanceDate,
                    p.PunchInTime,
                    p.PunchOutTime,
                    p.PunchInLocation,
                    p.PunchOutLocation,
                    p.SessionHours
                };
            }).ToList();

            return Ok(new { success = true, data = result });
        }

        #region ADMIN LEAVE MANAGEMENT ENDPOINTS

        // Affiliates that have any leave or attendance record (Leave page filter dropdown)
        [HttpGet("admin/affiliate-list")]
        public async Task<IActionResult> GetLeaveAffiliateList()
        {
            if (!IsAdminSession()) return AdminOnly();

            var ids = await _context.AffiliateLeaves.AsNoTracking().Where(x => !x.IsDeleted).Select(x => x.AffiliateId)
                .Union(_context.AffiliateAttendances.AsNoTracking().Where(x => !x.IsDeleted).Select(x => x.AffiliateId))
                .Distinct()
                .ToListAsync();
            var intIds = ids.Where(x => x > 0 && x <= int.MaxValue).Select(x => (int)x).ToList();

            var list = await _context.Users.AsNoTracking()
                .Where(u => intIds.Contains(u.UserID))
                .Where(u => _context.ActiveUserIds().Contains(u.UserID))   // inactive affiliates are not listed
                .Select(u => new
                {
                    userID = u.UserID,
                    name = ((u.FirstName ?? "") + " " + (u.LastName ?? "")).Trim(),
                    userCode = u.UserCode ?? ""
                })
                .OrderBy(u => u.name)
                .ToListAsync();

            return Ok(new { success = true, data = list });
        }

        [HttpGet("admin/leave/list")]
        public async Task<IActionResult> GetAdminLeaveList([FromQuery] string? status, [FromQuery] long? affiliateId, [FromQuery] DateTime? fromDate, [FromQuery] DateTime? toDate)
        {
            if (!IsAdminSession()) return AdminOnly();

            var query = _context.AffiliateLeaves
                .Where(x => !x.IsDeleted)
                .AsQueryable();

            if (!string.IsNullOrEmpty(status) && status != "All")
            {
                query = query.Where(x => x.Status == status);
            }

            if (affiliateId.HasValue && affiliateId > 0)
            {
                query = query.Where(x => x.AffiliateId == affiliateId.Value);
            }

            if (fromDate.HasValue)
            {
                query = query.Where(x => x.ToDate >= fromDate.Value.Date);
            }

            if (toDate.HasValue)
            {
                query = query.Where(x => x.FromDate <= toDate.Value.Date);
            }

            var list = await query
                .Join(_context.Users,
                    leave => leave.AffiliateId,
                    aff => aff.UserID,
                    (leave, aff) => new
                    {
                        leave.Id,
                        leave.AffiliateId,
                        AffiliateName = aff.FirstName + " " + aff.LastName,
                        aff.UserCode,
                        leave.FromDate,
                        leave.ToDate,
                        leave.Reason,
                        leave.Status,
                        leave.AdminRemarks,
                        leave.CreatedDate,
                        leave.ActionDate
                    })
                .OrderByDescending(x => x.CreatedDate)
                .ToListAsync();

            return Ok(new { success = true, data = list });
        }

        [HttpGet("admin/leave/stats")]
        public async Task<IActionResult> GetAdminLeaveStats()
        {
            if (!IsAdminSession()) return AdminOnly();

            var today = GetIstTimeForAdmin().Date;

            var byStatus = await _context.AffiliateLeaves.AsNoTracking()
                .Where(x => !x.IsDeleted)
                .GroupBy(x => x.Status)
                .Select(g => new { Status = g.Key, Count = g.Count() })
                .ToListAsync();
            var tomorrow = today.AddDays(1);
            var todayRequests = await _context.AffiliateLeaves.AsNoTracking()
                .CountAsync(x => !x.IsDeleted && x.CreatedDate >= today && x.CreatedDate < tomorrow);

            int Count(string s) => byStatus.Where(x => x.Status == s).Sum(x => x.Count);
            var totalRequests = byStatus.Sum(x => x.Count);
            var pendingRequests = Count("Pending");
            var approvedRequests = Count("Approved");
            var rejectedRequests = Count("Rejected");

            return Ok(new
            {
                success = true,
                total = totalRequests,
                todayNew = todayRequests,
                pending = pendingRequests,
                approved = approvedRequests,
                rejected = rejectedRequests
            });
        }

        [HttpPost("admin/leave/update-status")]
        public async Task<IActionResult> UpdateLeaveStatus([FromBody] AdminLeaveUpdateModel model)
        {
            if (!IsAdminSession()) return AdminOnly();

            if (model == null || model.LeaveId <= 0)
            {
                return BadRequest(new { success = false, message = "Invalid request data." });
            }

            var leave = await _context.AffiliateLeaves.FirstOrDefaultAsync(x => x.Id == model.LeaveId && !x.IsDeleted);
            if (leave == null)
            {
                return NotFound(new { success = false, message = "Leave request not found." });
            }

            if (model.Status != "Approved" && model.Status != "Rejected")
            {
                return BadRequest(new { success = false, message = "Invalid status value." });
            }

            leave.Status = model.Status;
            leave.AdminRemarks = string.IsNullOrWhiteSpace(model.Remarks) ? null : model.Remarks.Trim();
            leave.ActionDate = GetIstTimeForAdmin();
            leave.ModifiedDate = leave.ActionDate;

            await _context.SaveChangesAsync();

            return Ok(new { success = true, message = $"Leave request has been {model.Status.ToLower()} successfully." });
        }

        #endregion
    }
    public class AdminLeaveUpdateModel
    {
        public long LeaveId { get; set; }
        public string Status { get; set; } = string.Empty; 
        public string? Remarks { get; set; }
    }
    public class PunchModel
    {
        public string Action { get; set; } = "In";
        public string? Location { get; set; }
    }
    public class LeaveApplyModel
    {
        public DateTime FromDate { get; set; }
        public DateTime ToDate { get; set; }
        public string Reason { get; set; } = string.Empty;
    }


}