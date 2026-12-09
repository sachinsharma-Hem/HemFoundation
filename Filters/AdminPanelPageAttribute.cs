using HemFoundation.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace HemFoundation.Filters
{
    /// <summary>
    /// Admin panel pages. "IsAdminLoggedIn" is "true" for every login (affiliate, school, teacher,
    /// student, parent), so on its own it let a portal user open any admin page by typing its URL.
    ///
    /// - Admin panel account (session "AdminId"): allowed, as before.
    /// - Not logged in: sent to the home page, as before.
    /// - Portal user: allowed only on a page that one of their roles has as a menu (Role Management
    ///   → Rights), because some admin-layout pages are shared with portal roles. Anything else
    ///   sends them back to their own dashboard. The admin dashboard is never shown to them.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
    public class AdminPanelPageAttribute : Attribute, IAsyncActionFilter
    {
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var http = context.HttpContext;
            var s = http.Session;

            if (s.GetString("IsAdminLoggedIn") != "true") { context.Result = new RedirectResult("/"); return; }
            if (long.TryParse(s.GetString("AdminId"), out long adminId) && adminId > 0) { await next(); return; }

            string path = Normalize(http.Request.Path.Value);
            if (path != "/admin/dashboard" && await PortalRoleHasMenuAsync(http, path)) { await next(); return; }

            context.Result = new RedirectResult(OwnHome(s.GetString("DefaultURL")));
        }

        /// <summary>The portal user's own dashboard (never an admin page, so no redirect loop).</summary>
        private static string OwnHome(string? defaultUrl)
        {
            string u = (defaultUrl ?? "").Trim();
            bool local = u.StartsWith('/') && !u.StartsWith("//");
            return local && !Normalize(u).StartsWith("/admin") ? u : "/Home/Index";
        }

        private static string Normalize(string? url)
        {
            string u = (url ?? "").Split('?', '#')[0].Trim().ToLowerInvariant().TrimEnd('/');
            if (u.EndsWith("/index")) u = u[..^"/index".Length];
            return u.Length == 0 ? "/" : (u.StartsWith('/') ? u : "/" + u);
        }

        private static async Task<bool> PortalRoleHasMenuAsync(HttpContext http, string path)
        {
            var db = http.RequestServices.GetRequiredService<ApplicationDbContext>();
            var roleNames = new List<string>();
            string? aspId = http.Session.GetString("AspNetUserID");
            if (!string.IsNullOrEmpty(aspId))
                roleNames = await (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id
                                   where ur.UserId == aspId && r.Name != null select r.Name!).ToListAsync();
            string? primary = http.Session.GetString("UserRole");
            if (!string.IsNullOrWhiteSpace(primary)) roleNames.Add(primary);
            if (roleNames.Any(HemFoundation.Common.Utility.IsParentRole)) roleNames.AddRange(HemFoundation.Common.Utility.ParentRoleNames);
            roleNames = roleNames.Distinct().ToList();
            if (roleNames.Count == 0) return false;

            var menus = await (from rm in db.RoleMenuRights
                               join r in db.Roles on rm.RoleId equals r.Id
                               join m in db.Menus on rm.MenuId equals m.Id
                               where roleNames.Contains(r.Name!) && rm.CanView && rm.IsActive && !rm.IsDeleted
                                     && m.IsActive && !m.IsDeleted
                               select new { m.RouteUrl, m.Controller, m.Action }).ToListAsync();
            return menus.Any(m =>
                (!string.IsNullOrWhiteSpace(m.RouteUrl) && Normalize(m.RouteUrl) == path) ||
                (!string.IsNullOrWhiteSpace(m.Controller) && Normalize($"/{m.Controller}/{m.Action}") == path));
        }
    }
}
