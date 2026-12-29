using HemFoundation.Data;
using HemFoundation.Models.Entities;
using HemFoundation.Models.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace HemFoundation.Controllers.Api
{
    [Route("api/usermanagement")]
    [ApiController]
    public class UserManagementApiController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly RoleManager<IdentityRole> _roleManager;

        public UserManagementApiController(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            RoleManager<IdentityRole> roleManager)
        {
            _context = context;
            _userManager = userManager;
            _roleManager = roleManager;
        }


        

        // =====================================================================
        // Paged user list: filtering, search and paging run in the database,
        // so the page no longer downloads every user (with passwords) at once.
        // =====================================================================
        [HttpGet("users")]
        public async Task<IActionResult> GetUsersPage(
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50,
            [FromQuery] string? role = null,
            [FromQuery] string? status = null,
            [FromQuery] string? date = null,
            [FromQuery] string? search = null,
            [FromServices] Microsoft.Extensions.Caching.Memory.IMemoryCache? cache = null)
        {
            try
            {
                page = Math.Max(1, page);
                pageSize = Math.Clamp(pageSize, 10, 200);

                var query = FilteredUsers(role, status, date, search);

                // Grouping (instead of WHERE isactive) also works when the column is bit(1).
                var statusCounts = await query
                    .GroupBy(u => u.isactive)
                    .Select(g => new { IsActive = g.Key, Count = g.Count() })
                    .ToListAsync();
                int total = statusCounts.Sum(x => x.Count);
                int active = statusCounts.Where(x => x.IsActive).Sum(x => x.Count);

                var rows = await query
                    .OrderByDescending(x => x.createddate)
                    .ThenByDescending(x => x.userid)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .Select(u => new
                    {
                        id = u.userid,
                        identityId = u.aspnetuserid ?? u.userid.ToString(),
                        userCode = u.username ?? ("USR-" + u.userid),
                        username = u.username ?? "-",
                        fullName = ((u.firstname ?? "") + " " + (u.lastname ?? "")).Trim(),
                        email = u.emailid ?? "-",
                        phoneNumber = u.mobileno ?? "-",
                        password = u.password_ ?? "-",
                        portalName = u.UserRoles ?? "User",
                        address = u.addressline1 ?? "-",
                        pincode = u.pincode ?? "-",
                        createdDate = u.createddate,
                        isActive = u.isactive
                    })
                    .ToListAsync();

                // Admin accounts: rows of hf_view_users that come from "Admins" (userid = "Admins"."Id" and the same
                // login id) and users who already have an admin account. Neither gets "Make admin".
                var identityIds = rows.Select(r => r.identityId).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
                var adminLogins = await _context.Admins.AsNoTracking()
                    .Where(a => !a.IsDeleted && identityIds.Contains(a.IdentityUserId))
                    .Select(a => new { a.Id, a.IdentityUserId })
                    .ToListAsync();
                var adminRowKeys = adminLogins.Select(a => a.Id + "|" + a.IdentityUserId).ToHashSet();
                var hasAdminLogin = adminLogins.Select(a => a.IdentityUserId).ToHashSet();

                var items = rows.Select(u => new
                {
                    u.id, u.identityId, u.userCode, u.username, u.fullName, u.email, u.phoneNumber,
                    u.password, u.portalName, city = "-", state = "-", u.address, u.pincode,
                    createdDate = u.createdDate.HasValue ? u.createdDate.Value.ToString("dd MMM yyyy, hh:mm tt") : "-",
                    u.isActive,
                    isAdminRow = adminRowKeys.Contains(u.id + "|" + u.identityId),
                    hasAdminAccount = hasAdminLogin.Contains(u.identityId)
                });

                // Role badges: counted in the database across all users, kept for 2 minutes.
                Dictionary<string, int>? roleCounts = null;
                if (cache == null || !cache.TryGetValue("usermanagement:role-counts", out roleCounts) || roleCounts == null)
                {
                    roleCounts = (await _context.Database.SqlQueryRaw<RoleCountRow>(
                            """
                            SELECT btrim(r) AS "Role", count(*)::int AS "Count"
                            FROM public.hf_view_users u,
                                 unnest(string_to_array(COALESCE(NULLIF(u."UserRoles", ''), 'User'), ',')) AS r
                            WHERE btrim(r) <> ''
                            GROUP BY btrim(r)
                            """).ToListAsync())
                        .ToDictionary(x => x.Role, x => x.Count);

                    cache?.Set("usermanagement:role-counts", roleCounts, TimeSpan.FromMinutes(2));
                }

                return Ok(new
                {
                    success = true,
                    page,
                    pageSize,
                    total,
                    active,
                    inactive = total - active,
                    roleCounts,
                    data = items
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to load users.",
                    error = ex.InnerException?.Message ?? ex.Message
                });
            }
        }

        // Same filters as the user list (role, status, registered date, search).
        private IQueryable<HfViewUser> FilteredUsers(string? role, string? status, string? date, string? search)
        {
                // "isactive" is boolean on some databases and bit(1) on others. A bit column
                // cannot be used directly as a WHERE condition, so the status filter compares
                // its text form ('1' / 'true'), which works for both types.
                var query = status == "active"
                    ? _context.HfViewUsers.FromSqlRaw("SELECT * FROM public.hf_view_users WHERE isactive::text IN ('1', 'true')")
                    : status == "inactive"
                        ? _context.HfViewUsers.FromSqlRaw("SELECT * FROM public.hf_view_users WHERE isactive IS NULL OR isactive::text NOT IN ('1', 'true')")
                        : _context.HfViewUsers.AsQueryable();
                query = query.AsNoTracking();

                if (!string.IsNullOrWhiteSpace(role))
                {
                    // UserRoles is a comma separated list; match a whole role name.
                    string r = role.Trim();
                    query = query.Where(u => u.UserRoles != null &&
                        ("," + u.UserRoles.Replace(", ", ",") + ",").Contains("," + r + ","));
                }

                var today = DateTime.Today;
                if (date == "today") query = query.Where(u => u.createddate >= today);
                else if (date == "7days") query = query.Where(u => u.createddate >= today.AddDays(-6));
                else if (date == "30days") query = query.Where(u => u.createddate >= today.AddDays(-29));

                if (!string.IsNullOrWhiteSpace(search))
                {
                    string pattern = "%" + search.Trim()
                        .Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

                    query = query.Where(u =>
                        EF.Functions.ILike((u.firstname ?? "") + " " + (u.lastname ?? ""), pattern, "\\") ||
                        EF.Functions.ILike(u.username ?? "", pattern, "\\") ||
                        EF.Functions.ILike(u.mobileno ?? "", pattern, "\\") ||
                        EF.Functions.ILike(u.emailid ?? "", pattern, "\\") ||
                        ("usr-" + u.userid.ToString()).Contains(search.Trim().ToLower()));
                }

            return query;
        }

        // =====================================================================
        // Excel of the users ticked in the list. With nothing ticked: every user
        // that matches the current filters. Admin panel accounts only.
        // =====================================================================
        public class UserExportRequest
        {
            public List<string>? Ids { get; set; }
            public string? Role { get; set; }
            public string? Status { get; set; }
            public string? Date { get; set; }
            public string? Search { get; set; }
        }

        [HttpPost("export")]
        public async Task<IActionResult> ExportUsers([FromBody] UserExportRequest request)
        {
            if (!long.TryParse(HttpContext.Session.GetString("AdminId"), out long adminId) || adminId <= 0)
                return Unauthorized(new { success = false, message = "Admin login required." });

            request ??= new UserExportRequest();
            var query = FilteredUsers(request.Role, request.Status, request.Date, request.Search);

            var ids = (request.Ids ?? new()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            if (ids.Count > 0)
            {
                var numericIds = ids.Select(x => long.TryParse(x, out var n) ? n : -1L).Where(n => n > 0).ToList();
                query = query.Where(u => (u.aspnetuserid != null && ids.Contains(u.aspnetuserid)) ||
                                         (u.aspnetuserid == null && numericIds.Contains(u.userid)));
            }

            var rows = await query
                .OrderByDescending(x => x.createddate)
                .ThenByDescending(x => x.userid)
                .Take(100000)
                .Select(u => new
                {
                    u.userid,
                    u.username,
                    Name = ((u.firstname ?? "") + " " + (u.lastname ?? "")).Trim(),
                    u.emailid,
                    u.mobileno,
                    u.UserRoles,
                    u.addressline1,
                    u.pincode,
                    u.createddate,
                    u.isactive
                })
                .ToListAsync();

            using var wb = new ClosedXML.Excel.XLWorkbook();
            var ws = wb.Worksheets.Add("Users");
            string[] headers = { "S.No.", "User Code", "Username", "Name", "Email", "Mobile", "Role", "Address", "PIN", "Registered", "Status" };
            for (int c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];

            int r = 2;
            foreach (var u in rows)
            {
                ws.Cell(r, 1).Value = r - 1;
                ws.Cell(r, 2).Value = "USR-" + u.userid;
                ws.Cell(r, 3).Value = u.username ?? "";
                ws.Cell(r, 4).Value = u.Name;
                ws.Cell(r, 5).Value = u.emailid ?? "";
                ws.Cell(r, 6).SetValue(u.mobileno ?? "");
                ws.Cell(r, 7).Value = string.IsNullOrWhiteSpace(u.UserRoles) ? "User" : u.UserRoles;
                ws.Cell(r, 8).Value = u.addressline1 ?? "";
                ws.Cell(r, 9).SetValue(u.pincode ?? "");
                if (u.createddate.HasValue)
                {
                    ws.Cell(r, 10).Value = u.createddate.Value;
                    ws.Cell(r, 10).Style.DateFormat.Format = "dd-MMM-yyyy hh:mm AM/PM";
                }
                ws.Cell(r, 11).Value = u.isactive ? "Active" : "Inactive";
                r++;
            }

            var header = ws.Range(1, 1, 1, headers.Length);
            header.Style.Font.Bold = true;
            header.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#E8F0FE");
            ws.SheetView.FreezeRows(1);
            if (rows.Count > 0) ws.Range(1, 1, r - 1, headers.Length).SetAutoFilter();
            ws.Columns().AdjustToContents(1, Math.Min(r, 500));
            foreach (var col in ws.ColumnsUsed()) if (col.Width > 60) col.Width = 60;

            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return File(ms.ToArray(),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"Users_{DateTime.Now:yyyyMMdd_HHmm}.xlsx");
        }

        public class RoleCountRow
        {
            public string Role { get; set; } = "";
            public int Count { get; set; }
        }

        [HttpGet("all-users")]
        public async Task<IActionResult> GetAllUsersList()
        {
            try
            {
                var list = await _context.HfViewUsers
                    .AsNoTracking()
                    .OrderByDescending(x => x.createddate)
                    .Select(u => new
                    {
                        id = u.userid,

                        identityId =
                            u.aspnetuserid ??
                            u.userid.ToString(),

                        userCode =
                            u.username ??
                            ("USR-" + u.userid),

                        username =
                            u.username ?? "-",

                        fullName =
                            ((u.firstname ?? "") + " " +
                             (u.lastname ?? "")).Trim(),

                        email =
                            u.emailid ?? "-",

                        phoneNumber =
                            u.mobileno ?? "-",

                        password =
                            u.password_ ?? "-",

                        portalName =
                            u.UserRoles ?? "User",

                        city = "-",

                        state = "-",

                        address =
                            u.addressline1 ?? "-",

                        pincode =
                            u.pincode ?? "-",

                        createdDate =
                            u.createddate.HasValue
                                ? u.createddate.Value.ToString(
                                    "dd MMM yyyy, hh:mm tt")
                                : "-",

                        isActive =
                            u.isactive
                    })
                    .ToListAsync();


                var roleCounts =
                    new Dictionary<string, int>();


                foreach (var user in list)
                {
                    var roles =
                        (user.portalName ?? "User")
                        .Split(
                            ',',
                            StringSplitOptions.RemoveEmptyEntries)
                        .Select(x => x.Trim());


                    foreach (var role in roles)
                    {
                        if (roleCounts.ContainsKey(role))
                        {
                            roleCounts[role]++;
                        }
                        else
                        {
                            roleCounts[role] = 1;
                        }
                    }
                }


                return Ok(new
                {
                    success = true,
                    totalUsers = list.Count,
                    roleCounts = roleCounts,
                    data = list
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to load users.",
                    error =
                        ex.InnerException?.Message ??
                        ex.Message
                });
            }
        }

        [HttpGet("roles-list")]
        public async Task<IActionResult> GetAspNetRoles()
        {
            try
            {
                var roles = await _context.Database
                    .SqlQueryRaw<RoleDto>(
                        """
                        SELECT 
                            id,
                            "Name" AS "RoleName"
                        FROM public.aspnetroles
                        """
                    )
                    .ToListAsync();


                return Ok(new
                {
                    success = true,
                    data = roles
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "Failed to load roles.",
                    error =
                        ex.InnerException?.Message ??
                        ex.Message
                });
            }
        }

        [HttpPost("update-role")]
        public async Task<IActionResult> UpdateUserRole(
            [FromBody] UpdateUserRoleDto model)
        {
            if (model == null ||
                string.IsNullOrWhiteSpace(model.IdentityId) ||
                string.IsNullOrWhiteSpace(model.RoleName))
            {
                return BadRequest(new
                {
                    success = false,
                    message =
                        "User ID and Role Name are required."
                });
            }


            try
            {
                var user =
                    await _context.Users
                        .FirstOrDefaultAsync(
                            u =>
                                u.AspNetUserID ==
                                model.IdentityId ||
                                u.UserID.ToString() ==
                                model.IdentityId);


                string actualIdentityId =
                    user?.AspNetUserID ??
                    model.IdentityId;


                var targetRole =
                    _context.Roles
                        .AsEnumerable()
                        .FirstOrDefault(
                            r =>
                                r.Name != null &&
                                r.Name.Equals(
                                    model.RoleName.Trim(),
                                    StringComparison
                                        .OrdinalIgnoreCase));


                if (targetRole == null)
                {
                    return BadRequest(new
                    {
                        success = false,
                        message =
                            $"Role '{model.RoleName}' does not exist in system."
                    });
                }


                var existingUserRoles =
                    await _context
                        .Set<IdentityUserRole<string>>()
                        .Where(
                            ur =>
                                ur.UserId ==
                                actualIdentityId)
                        .ToListAsync();


                if (existingUserRoles.Any())
                {
                    _context
                        .Set<IdentityUserRole<string>>()
                        .RemoveRange(
                            existingUserRoles);
                }


                _context
                    .Set<IdentityUserRole<string>>()
                    .Add(
                        new IdentityUserRole<string>
                        {
                            UserId =
                                actualIdentityId,

                            RoleId =
                                targetRole.Id
                        });


                await _context.SaveChangesAsync();


                return Ok(new
                {
                    success = true,
                    message =
                        $"User role updated to '{targetRole.Name}' successfully!"
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message =
                        "Failed to update user role.",
                    error =
                        ex.InnerException?.Message ??
                        ex.Message
                });
            }
        }

        [HttpDelete("delete/{identityId}")]
        public async Task<IActionResult> DeleteUser(string identityId)
        {
            if (string.IsNullOrWhiteSpace(identityId))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Invalid user ID."
                });
            }

            await using var transaction =
                await _context.Database.BeginTransactionAsync();

            try
            {
                

                var userExists =
                    await _context.Database
                        .SqlQueryRaw<int>(
                            """
                    SELECT COUNT(*) AS "Value"
                    FROM public.users
                    WHERE aspnetuserid = {0}
                    """,
                            identityId
                        )
                        .FirstOrDefaultAsync();


                var aspNetUserExists =
                    await _context.Database
                        .SqlQueryRaw<int>(
                            """
                    SELECT COUNT(*) AS "Value"
                    FROM public.aspnetusers
                    WHERE id = {0}
                    """,
                            identityId
                        )
                        .FirstOrDefaultAsync();


                if (userExists == 0 && aspNetUserExists == 0)
                {
                    await transaction.RollbackAsync();

                    return NotFound(new
                    {
                        success = false,
                        message = "User not found."
                    });
                }

                var usersUpdated =
                    await _context.Database
                        .ExecuteSqlInterpolatedAsync(
                            $"""
                    UPDATE public.users
                    SET
                        isactive = B'0',
                        isuserdeactivated = B'1',
                        accesstoken = NULL,
                        modifieddate = CURRENT_TIMESTAMP
                    WHERE aspnetuserid = {identityId}
                    """
                        );

                var securityStamp =
                    Guid.NewGuid().ToString();


                var identityUpdated =
                    await _context.Database
                        .ExecuteSqlInterpolatedAsync(
                            $"""
                    UPDATE public.aspnetusers
                    SET
                        lockoutenabled = true,
                        lockoutenddateutc =
                            CURRENT_TIMESTAMP +
                            INTERVAL '100 years',
                        securitystamp = {securityStamp},
                        accessfailedcount = 0
                    WHERE id = {identityId}
                    """
                        );


                await transaction.CommitAsync();


                return Ok(new
                {
                    success = true,

                    message =
                        "User deactivated and account locked successfully.",

                    usersUpdated =
                        usersUpdated,

                    identityUpdated =
                        identityUpdated
                });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();

                return StatusCode(500, new
                {
                    success = false,

                    message =
                        "Failed to deactivate user.",

                    error =
                        ex.InnerException?.Message ??
                        ex.Message
                });
            }
        }

        [HttpPost("delete-batch")]
        public async Task<IActionResult> DeleteUsersBatch(
            [FromBody] BatchDeleteUsersDto model)
        {
            if (model == null ||
                model.IdentityIds == null ||
                model.IdentityIds.Count == 0)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Please select at least one user."
                });
            }


            var identityIds =
                model.IdentityIds
                    .Where(x =>
                        !string.IsNullOrWhiteSpace(x))
                    .Select(x =>
                        x.Trim())
                    .Distinct()
                    .ToList();


            if (!identityIds.Any())
            {
                return BadRequest(new
                {
                    success = false,
                    message = "No valid users selected."
                });
            }


            await using var transaction =
                await _context.Database.BeginTransactionAsync();


            try
            {
                int usersUpdated = 0;

                int accountsLocked = 0;

                foreach (var identityId in identityIds)
                {
                    var affected =
                        await _context.Database
                            .ExecuteSqlInterpolatedAsync(
                                $"""
                        UPDATE public.users
                        SET
                            isactive = B'0',
                            isuserdeactivated = B'1',
                            accesstoken = NULL,
                            modifieddate = CURRENT_TIMESTAMP
                        WHERE aspnetuserid = {identityId}
                        """
                            );

                    usersUpdated += affected;
                }


                foreach (var identityId in identityIds)
                {
                    var securityStamp =
                        Guid.NewGuid().ToString();


                    var affected =
                        await _context.Database
                            .ExecuteSqlInterpolatedAsync(
                                $"""
                        UPDATE public.aspnetusers
                        SET
                            lockoutenabled = true,
                            lockoutenddateutc =
                                CURRENT_TIMESTAMP +
                                INTERVAL '100 years',
                            securitystamp = {securityStamp},
                            accessfailedcount = 0
                        WHERE id = {identityId}
                        """
                            );


                    accountsLocked += affected;
                }



                await transaction.CommitAsync();


                return Ok(new
                {
                    success = true,

                    deletedCount =
                        usersUpdated,

                    lockedCount =
                        accountsLocked,

                    message =
                        $"{usersUpdated} user(s) deactivated and " +
                        $"{accountsLocked} account(s) locked successfully."
                });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();


                return StatusCode(500, new
                {
                    success = false,

                    message =
                        "Failed to deactivate selected users.",

                    error =
                        ex.InnerException?.Message ??
                        ex.Message
                });
            }
        }
    }


    public class RoleDto
    {
        public string id { get; set; } = string.Empty;

        public string RoleName { get; set; } = string.Empty;
    }


    public class UpdateUserRoleDto
    {
        public string IdentityId { get; set; } = string.Empty;

        public string RoleName { get; set; } = string.Empty;
    }


    public class BatchDeleteUsersDto
    {
        public List<string> IdentityIds { get; set; } = new();
    }
}