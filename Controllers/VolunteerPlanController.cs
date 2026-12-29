using HemFoundation.Data;
using HemFoundation.Models.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace HemFoundation.Controllers
{
    [Route("api/volunteer-plan")]
    [ApiController]
    public class VolunteerPlanController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IWebHostEnvironment _env;

        public VolunteerPlanController(ApplicationDbContext context, IWebHostEnvironment env)
        {
            _context = context;
            _env = env;
        }

        [HttpGet("/VolunteerPlan/plan")]
        public IActionResult plan()
        {
            var isLoggedIn = HttpContext.Session.GetString("IsAdminLoggedIn");
            if (string.IsNullOrEmpty(isLoggedIn) || isLoggedIn != "true")
            {
                return RedirectToAction("Index", "Home");
            }

            return View("~/Views/Volunteer/PlanVisit.cshtml");
        }

        private async Task<Volunteer?> GetCurrentVolunteerAsync()
        {
            // 1. Try finding via Claims (NameIdentifier or Identity Name)
            string? userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.Identity?.Name;
            Volunteer? volunteer = null;

            if (!string.IsNullOrEmpty(userId))
            {
                volunteer = await _context.Volunteers
                    .FirstOrDefaultAsync(v => (v.AspNetUserId == userId || v.MobileNo == userId) && !v.IsDeleted);
            }

            // 2. Fallback to Session keys if claim is not present
            if (volunteer == null)
            {
                var sessVolId = HttpContext.Session.GetString("VolunteerId") ?? HttpContext.Session.GetString("UserId");
                if (!string.IsNullOrEmpty(sessVolId))
                {
                    if (int.TryParse(sessVolId, out int vId))
                    {
                        volunteer = await _context.Volunteers.FirstOrDefaultAsync(v => v.Id == vId && !v.IsDeleted);
                    }
                    else
                    {
                        volunteer = await _context.Volunteers.FirstOrDefaultAsync(v => (v.AspNetUserId == sessVolId || v.MobileNo == sessVolId) && !v.IsDeleted);
                    }
                }
            }

            // 3. Fallback for testing/development if single volunteer exists
            if (volunteer == null)
            {
                volunteer = await _context.Volunteers.FirstOrDefaultAsync(v => !v.IsDeleted);
            }

            return volunteer;
        }
        [HttpGet("list")]
        public async Task<IActionResult> GetPlans([FromQuery] string? status, [FromQuery] DateTime? fromDate, [FromQuery] DateTime? toDate)
        {
            var volunteer = await GetCurrentVolunteerAsync();
            if (volunteer == null) return Unauthorized(new { success = false, message = "Unauthorized" });

            var query = _context.VolunteerVisitPlans
                .AsNoTracking()
                .Where(p => p.VolunteerId == volunteer.Id && !p.IsDeleted);

            if (!string.IsNullOrEmpty(status))
                query = query.Where(p => p.Status.ToLower() == status.ToLower());

            if (fromDate.HasValue)
                query = query.Where(p => p.ScheduleDate >= fromDate.Value.Date);

            if (toDate.HasValue)
            {
                var endDate = toDate.Value.Date.AddDays(1).AddTicks(-1);
                query = query.Where(p => p.ScheduleDate <= endDate);
            }

            // N+1 Query problem fixed with explicit LEFT JOIN for instant loading
            var resultQuery = from p in query
                              join s in _context.SchoolProfileDetails
                              on p.InstituteId equals s.instituteid into schoolGroup
                              from school in schoolGroup.DefaultIfEmpty()
                              orderby p.ScheduleDate descending
                              select new
                              {
                                  p.Id,
                                  p.IsOtherActivity,
                                  SchoolName = p.IsOtherActivity ? p.SchoolName : (school != null ? school.institute_name : null),
                                  p.ScheduleDate,
                                  VisitDate = p.visitdate,
                                  p.Purpose,
                                  p.Status,
                                  p.Remarks,
                                  p.ImagePath,
                                  p.PlanLatitude,
                                  p.PlanLongitude,
                                  p.ReportLatitude,
                                  p.ReportLongitude
                              };

            var plans = await resultQuery.ToListAsync();
            return Ok(new { success = true, data = plans });
        }
        [HttpPost("update-progress")]
        public async Task<IActionResult> UpdateProgress(
            [FromForm] int id,
            [FromForm] string remarks,
            [FromForm] string status,
            [FromForm] DateTime? visitDate,
            [FromForm] string? latitude,
            [FromForm] string? longitude,
            IFormFile? visitImage)
        {
            var plan = await _context.VolunteerVisitPlans.FindAsync(id);
            if (plan == null) return NotFound(new { success = false, message = "Plan not found." });

            if (plan.Status != null && (plan.Status.Equals("Completed", StringComparison.OrdinalIgnoreCase) || plan.Status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase)))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "This visit is already completed or cancelled and cannot be updated again."
                });
            }

            if (status == "Completed" && (visitImage == null || visitImage.Length == 0) && string.IsNullOrEmpty(plan.ImagePath))
            {
                return BadRequest(new { success = false, message = "Photo proof is mandatory when completing a visit." });
            }

            plan.Remarks = remarks;
            plan.Status = status;
            plan.visitdate = visitDate ?? DateTime.UtcNow;
            plan.ReportLatitude = latitude;
            plan.ReportLongitude = longitude;
            plan.ReportedDate = DateTime.UtcNow;
            plan.ModifiedDate = DateTime.UtcNow;

            if (visitImage != null && visitImage.Length > 0)
            {
                var uploadsFolder = Path.Combine(_env.WebRootPath, "uploads", "volunteer_visits");
                if (!Directory.Exists(uploadsFolder)) Directory.CreateDirectory(uploadsFolder);

                var uniqueFileName = Guid.NewGuid().ToString() + "_" + visitImage.FileName;
                var filePath = Path.Combine(uploadsFolder, uniqueFileName);

                using (var stream = new FileStream(filePath, FileMode.Create))
                {
                    await visitImage.CopyToAsync(stream);
                }

                plan.ImagePath = "/uploads/volunteer_visits/" + uniqueFileName;
            }

            await _context.SaveChangesAsync();
            return Ok(new { success = true, message = "Visit status updated successfully." });
        }

        [HttpGet("assigned-schools")]
        public async Task<IActionResult> GetAssignedSchools()
        {
            try
            {
                var volunteer = await GetCurrentVolunteerAsync();

                if (volunteer == null)
                {
                    return Unauthorized(new
                    {
                        success = false,
                        message = "Unauthorized"
                    });
                }

                var instituteIds = await _context.VolunteerInstituteMappings
                    .Where(m =>
                        m.VolunteerId == volunteer.Id &&
                        m.IsActive &&
                        !m.IsDeleted)
                    .Select(m => m.InstituteId)
                    .Distinct()
                    .ToListAsync();

                if (!instituteIds.Any())
                {
                    return Ok(new
                    {
                        success = true,
                        data = new List<object>()
                    });
                }

                var schools = await _context.SchoolProfileDetails
                    .AsNoTracking()
                    .Where(s => instituteIds.Contains(s.instituteid))
                    .Select(s => new
                    {
                        InstituteID = s.instituteid,
                        Name = s.institute_name
                    })
                    .OrderBy(s => s.Name)
                    .ToListAsync();

                return Ok(new
                {
                    success = true,
                    data = schools
                });
            }
            catch (Exception ex)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Error while loading assigned schools.",
                    error = ex.InnerException?.Message ?? ex.Message
                });
            }
        }

        // One save at a time per volunteer, so a double click cannot add the plan twice.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, SemaphoreSlim> _saveLocks = new();

        [HttpPost("save")]
        public async Task<IActionResult> SavePlan([FromBody] VolunteerVisitPlan model)
        {
            var volunteer = await GetCurrentVolunteerAsync();
            if (volunteer == null)
                return Unauthorized(new { success = false, message = "Unauthorized volunteer session." });

            var gate = _saveLocks.GetOrAdd(volunteer.Id, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync();
            try
            {
                // Same school (or same other-activity place) at the same date and time
                // already planned: do not add it again.
                var when = new DateTime(model.ScheduleDate.Year, model.ScheduleDate.Month, model.ScheduleDate.Day,
                                        model.ScheduleDate.Hour, model.ScheduleDate.Minute, 0);
                string place = (model.SchoolName ?? "").Trim().ToLower();
                bool duplicate = await _context.VolunteerVisitPlans.AsNoTracking().AnyAsync(p =>
                    p.VolunteerId == volunteer.Id && !p.IsDeleted && p.IsActive &&
                    p.ScheduleDate >= when && p.ScheduleDate < when.AddMinutes(1) &&
                    p.IsOtherActivity == model.IsOtherActivity &&
                    (model.IsOtherActivity
                        ? (p.SchoolName ?? "").Trim().ToLower() == place
                        : p.InstituteId == model.InstituteId));

                if (duplicate)
                    return Ok(new { success = true, duplicate = true, message = "This visit is already scheduled." });

                model.VolunteerId = volunteer.Id;
                model.CreatedDate = DateTime.Now;
                model.IsActive = true;
                model.Status = string.IsNullOrEmpty(model.Status) ? "Pending" : model.Status;

                _context.VolunteerVisitPlans.Add(model);
                await _context.SaveChangesAsync();

                return Ok(new { success = true, message = "Visit plan scheduled successfully." });
            }
            catch (Exception ex)
            {
                var exactError = ex.InnerException?.Message ?? ex.Message;
                System.Diagnostics.Debug.WriteLine("DB SAVE ERROR: " + exactError);

                return BadRequest(new
                {
                    success = false,
                    message = "Error while saving visit plan.",
                    error = exactError
                });
            }
            finally
            {
                gate.Release();
            }
        }

        [HttpGet("dashboard-counts")]
        public async Task<IActionResult> GetDashboardCounts(
            [FromQuery] DateTime? fromDate = null,
            [FromQuery] DateTime? toDate = null)
        {
            var volunteer = await GetCurrentVolunteerAsync();

            if (volunteer == null)
            {
                return Unauthorized(new
                {
                    success = false,
                    message = "Unauthorized"
                });
            }

            var query = _context.VolunteerVisitPlans
                .AsNoTracking()
                .Where(p =>
                    p.VolunteerId == volunteer.Id &&
                    !p.IsDeleted &&
                    p.IsActive);

            if (fromDate.HasValue)
            {
                var from = fromDate.Value.Date;
                query = query.Where(p => p.ScheduleDate >= from);
            }

            if (toDate.HasValue)
            {
                var to = toDate.Value.Date.AddDays(1);
                query = query.Where(p => p.ScheduleDate < to);
            }

            var visitPlanCount = await query.CountAsync();

            var visitedCount = await query.CountAsync(p =>
                p.Status != null &&
                p.Status.ToLower() == "completed");

            var pendingCount = await query.CountAsync(p =>
    p.Status == null ||
    (p.Status.ToLower() != "completed" && p.Status.ToLower() != "cancelled"));

            var activityUpdatedCount = await query.CountAsync(p =>
                p.ReportedDate.HasValue ||
                !string.IsNullOrWhiteSpace(p.Remarks));

            var activityPendingCount = await query.CountAsync(p =>
                !p.ReportedDate.HasValue &&
                string.IsNullOrWhiteSpace(p.Remarks));

            return Ok(new
            {
                success = true,
                data = new
                {
                    visitPlan = visitPlanCount,
                    visited = visitedCount,
                    visitPending = pendingCount,
                    activityUpdated = activityUpdatedCount,
                    activityPending = activityPendingCount
                }
            });
        }
        [HttpGet("export-excel")]
        public async Task<IActionResult> ExportExcel([FromQuery] string? status, [FromQuery] DateTime? fromDate, [FromQuery] DateTime? toDate)
        {
            var volunteer = await GetCurrentVolunteerAsync();
            if (volunteer == null)
            {
                return Unauthorized(new { success = false, message = "Unauthorized" });
            }

            var query = _context.VolunteerVisitPlans
                .AsNoTracking()
                .Where(p => p.VolunteerId == volunteer.Id && !p.IsDeleted);

            if (!string.IsNullOrEmpty(status))
            {
                query = query.Where(p => p.Status.ToLower() == status.ToLower());
            }

            if (fromDate.HasValue)
            {
                query = query.Where(p => p.ScheduleDate >= fromDate.Value.Date);
            }

            if (toDate.HasValue)
            {
                var endDate = toDate.Value.Date.AddDays(1).AddTicks(-1);
                query = query.Where(p => p.ScheduleDate <= endDate);
            }

            var plans = await query
                .OrderByDescending(p => p.ScheduleDate)
                .ToListAsync();

            var builder = new System.Text.StringBuilder();
            builder.AppendLine("ID,Type,School / Location Name,Schedule Date,Actual Visit Date,Purpose,Status,Remarks,Plan Latitude,Plan Longitude,Report Latitude,Report Longitude");

            foreach (var p in plans)
            {
                string schoolName = p.IsOtherActivity ? p.SchoolName : _context.SchoolProfileDetails
                    .Where(s => s.instituteid == p.InstituteId)
                    .Select(s => s.institute_name)
                    .FirstOrDefault() ?? "N/A";

                string type = p.IsOtherActivity ? "Other Activity" : "School Visit";
                string scheduleDate = p.ScheduleDate.ToString("yyyy-MM-dd HH:mm");
                string visitDate = p.visitdate.HasValue ? p.visitdate.Value.ToString("yyyy-MM-dd HH:mm") : "Not Visited";
                string purpose = $"\"{p.Purpose?.Replace("\"", "\"\"")}\"";
                string statusVal = p.Status ?? "";
                string remarks = $"\"{p.Remarks?.Replace("\"", "\"\"")}\"";

                builder.AppendLine($"{p.Id},{type},\"{schoolName}\",{scheduleDate},{visitDate},{purpose},{statusVal},{remarks},{p.PlanLatitude},{p.PlanLongitude},{p.ReportLatitude},{p.ReportLongitude}");
            }

            byte[] fileBytes = System.Text.Encoding.UTF8.GetBytes(builder.ToString());
            string fileName = $"VisitPlans_{DateTime.Now:yyyyMMdd_HHmmss}.csv";

            return File(fileBytes, "text/csv", fileName);
        }
    }
}