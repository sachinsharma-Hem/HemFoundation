using HemFoundation.Data;
using HemFoundation.DTOs;
using HemFoundation.Helpers;
using HemFoundation.Models.Entities;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HemFoundation.Controllers.Api
{
    [Route("api/menu")]
    [ApiController]
    public class MenuApiController : ControllerBase
    {
        private readonly ApplicationDbContext _context;

        public MenuApiController(ApplicationDbContext context)
        {
            _context = context;
        }

        /// <summary>Admin panel accounts only may change menus.</summary>
        private bool IsAdmin => HttpContext.Session.GetString("AdminId") != null;

        private IActionResult Fail(int status, string message) => StatusCode(status, new { success = false, message });

        [HttpGet("list")]
        public async Task<IActionResult> GetMenuList()
        {
            var menus = await _context.Menus
                .Where(m => m.IsDeleted == false)
                .OrderBy(m => m.ParentId).ThenBy(m => m.DisplayOrder).ThenBy(m => m.Id)
                .Select(m => new {
                    m.Id,
                    m.ParentId,
                    m.MenuName,
                    m.Area,
                    m.Controller,
                    m.Action,
                    m.RouteUrl,
                    m.Icon,
                    m.DisplayOrder,
                    m.MenuType,
                    m.IsVisible,
                    m.IsActive
                })
                .ToListAsync();

            // Which roles can see each menu (Role Management → rights), so the list shows who a menu is for.
            var rights = await (from r in _context.RoleMenuRights
                                join role in _context.Roles on r.RoleId equals role.Id
                                where r.CanView && r.IsActive && !r.IsDeleted
                                select new { r.MenuId, role.Name }).ToListAsync();
            var byMenu = rights.Where(x => x.Name != null).GroupBy(x => x.MenuId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.Name!).Distinct().OrderBy(n => n).ToList());

            // Roles used by admin panel accounts ("Admin" plus any role picked in User Management → Admin accounts).
            var adminRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AdminAccountsApiController.DefaultRole };
            try
            {
                if (await AdminAccountsApiController.HasRoleColumnAsync(_context))
                {
                    var conn = _context.Database.GetDbConnection();
                    foreach (var n in await conn.QueryAsync<string>(@"SELECT DISTINCT ""RoleName"" FROM public.""Admins""
                        WHERE ""RoleName"" IS NOT NULL AND ""RoleName"" <> '' AND ""IsDeleted"" = false"))
                        adminRoles.Add(n);
                }
            }
            catch { /* labels only */ }

            var data = menus.Select(m => new
            {
                m.Id, m.ParentId, m.MenuName, m.Area, m.Controller, m.Action, m.RouteUrl, m.Icon,
                m.DisplayOrder, m.MenuType, m.IsVisible, m.IsActive,
                Roles = byMenu.TryGetValue(m.Id, out var list) ? list : new List<string>()
            });
            return Ok(new { success = true, data, adminRoles = adminRoles.OrderBy(n => n).ToList() });
        }

        /// <summary>Next free order number under a parent (0 / null = top level).</summary>
        [HttpGet("next-order")]
        public async Task<IActionResult> NextOrder(long? parentId)
        {
            long? pid = parentId is null or 0 ? null : parentId;
            int max = await _context.Menus.Where(m => !m.IsDeleted && m.ParentId == pid)
                .Select(m => (int?)m.DisplayOrder).MaxAsync() ?? 0;
            return Ok(new { success = true, order = max + 1 });
        }

        /// <summary>The sibling (same parent) that already uses this order number, if any.</summary>
        private Task<Menu?> OrderTakenByAsync(long? parentId, int order, long exceptId) =>
            _context.Menus.Where(m => !m.IsDeleted && m.ParentId == parentId && m.DisplayOrder == order && m.Id != exceptId)
                .OrderBy(m => m.Id).FirstOrDefaultAsync();

        public class MoveIn { public string? Direction { get; set; } }

        /// <summary>
        /// Swaps a menu with the one just above/below it under the same parent. This is the only way to
        /// change the order of existing menus, so two menus can never share a number.
        /// </summary>
        [HttpPost("{id:long}/move")]
        public async Task<IActionResult> Move(long id, [FromBody] MoveIn body)
        {
            if (!IsAdmin) return Fail(403, "Only admin accounts can change menus.");
            var menu = await _context.Menus.FirstOrDefaultAsync(m => m.Id == id && !m.IsDeleted);
            if (menu == null) return Fail(404, "Menu not found.");
            bool up = string.Equals(body?.Direction, "up", StringComparison.OrdinalIgnoreCase);
            if (!up && !string.Equals(body?.Direction, "down", StringComparison.OrdinalIgnoreCase)) return Fail(400, "Choose up or down.");

            var siblings = await _context.Menus.Where(m => !m.IsDeleted && m.ParentId == menu.ParentId)
                .OrderBy(m => m.DisplayOrder).ThenBy(m => m.Id).ToListAsync();
            int i = siblings.FindIndex(m => m.Id == id);
            int j = up ? i - 1 : i + 1;
            if (j < 0 || j >= siblings.Count) return Fail(400, up ? "This menu is already at the top." : "This menu is already at the bottom.");

            var now = DateTimeHelper.UtcNow;
            // Old data may repeat numbers: give this group clean numbers 1..n (in the order shown) before swapping.
            bool clean = siblings.Select(m => m.DisplayOrder).Distinct().Count() == siblings.Count && siblings.All(m => m.DisplayOrder > 0);
            if (!clean)
                for (int k = 0; k < siblings.Count; k++)
                    if (siblings[k].DisplayOrder != k + 1) { siblings[k].DisplayOrder = k + 1; siblings[k].UpdatedOn = now; }

            var other = siblings[j];
            (menu.DisplayOrder, other.DisplayOrder) = (other.DisplayOrder, menu.DisplayOrder);
            menu.UpdatedOn = other.UpdatedOn = now;
            await _context.SaveChangesAsync();
            return Ok(new { success = true, message = $"\"{menu.MenuName}\" moved {(up ? "up" : "down")}." });
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetMenuById(long id)
        {
            var menu = await _context.Menus.FindAsync(id);
            if (menu == null || menu.IsDeleted)
                return NotFound(new { success = false, message = "Menu not found." });

            return Ok(new { success = true, data = menu });
        }

        [HttpPost("save")]
        public async Task<IActionResult> SaveMenu([FromBody] MenuDto dto)
        {
            if (!IsAdmin) return Fail(403, "Only admin accounts can change menus.");
            if (!ModelState.IsValid)
                return BadRequest(new { success = false, message = "Please fill all required fields correctly." });
            if (dto.DisplayOrder < 1) return Fail(400, "Order number must be 1 or more.");

            try
            {
                long? parentId = dto.ParentId is null or 0 ? null : dto.ParentId;
                if (parentId != null && parentId == dto.Id) return Fail(400, "A menu cannot be its own parent.");

                if (dto.Id == 0)
                {
                    var taken = await OrderTakenByAsync(parentId, dto.DisplayOrder, 0);
                    if (taken != null)
                        return Fail(409, $"Order {dto.DisplayOrder} is already used by \"{taken.MenuName}\" in this group. Use the next free number, then move the menu with the arrows.");
                    var newMenu = new Menu
                    {
                        ParentId = dto.ParentId == 0 ? null : dto.ParentId,
                        MenuName = dto.MenuName,
                        Area = dto.Area,
                        Controller = dto.Controller,
                        Action = dto.Action,
                        RouteUrl = dto.RouteUrl,
                        Icon = string.IsNullOrWhiteSpace(dto.Icon) ? "bi bi-folder" : dto.Icon,
                        DisplayOrder = dto.DisplayOrder,
                        MenuType = dto.ParentId > 0 ? 1 : 0,
                        PortalType = dto.PortalType,
                        IsVisible = dto.IsVisible,
                        IsActive = dto.IsActive,
                        IsDeleted = false,
                        CreatedOn = DateTimeHelper.UtcNow
                    };

                    _context.Menus.Add(newMenu);
                    await _context.SaveChangesAsync();
                    return Ok(new { success = true, message = "Menu created successfully!" });
                }
                else
                {
                    var existingMenu = await _context.Menus.FindAsync(dto.Id);
                    if (existingMenu == null || existingMenu.IsDeleted)
                        return NotFound(new { success = false, message = "Menu not found." });

                    // The order of an existing menu changes only by swapping (arrows), except when it moves to
                    // another parent: then it needs a number that is free there.
                    bool sameGroup = existingMenu.ParentId == parentId;
                    if (!sameGroup || existingMenu.DisplayOrder != dto.DisplayOrder)
                    {
                        var taken = await OrderTakenByAsync(parentId, dto.DisplayOrder, existingMenu.Id);
                        if (taken != null)
                            return Fail(409, sameGroup
                                ? $"Order {dto.DisplayOrder} is already used by \"{taken.MenuName}\". Use the up/down arrows in the list to swap places."
                                : $"Order {dto.DisplayOrder} is already used by \"{taken.MenuName}\" under the new parent. Use a free number.");
                    }

                    existingMenu.ParentId = parentId;
                    existingMenu.MenuName = dto.MenuName;
                    existingMenu.Area = dto.Area;
                    existingMenu.Controller = dto.Controller;
                    existingMenu.Action = dto.Action;
                    existingMenu.RouteUrl = dto.RouteUrl;
                    existingMenu.Icon = string.IsNullOrWhiteSpace(dto.Icon) ? "bi bi-folder" : dto.Icon;
                    existingMenu.DisplayOrder = dto.DisplayOrder;
                    existingMenu.MenuType = dto.ParentId > 0 ? 1 : 0;
                    existingMenu.IsVisible = dto.IsVisible;
                    existingMenu.IsActive = dto.IsActive;
                    existingMenu.UpdatedOn = DateTimeHelper.UtcNow;

                    await _context.SaveChangesAsync();
                    return Ok(new { success = true, message = "Menu updated successfully!" });
                }
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = "An error occurred while saving: " + ex.Message });
            }
        }

        [HttpDelete("delete/{id}")]
        public async Task<IActionResult> DeleteMenu(long id)
        {
            if (!IsAdmin) return Fail(403, "Only admin accounts can change menus.");
            var menu = await _context.Menus.FindAsync(id);
            if (menu == null || menu.IsDeleted)
                return NotFound(new { success = false, message = "Menu not found." });

            menu.IsDeleted = true;
            menu.IsActive = false;
            menu.UpdatedOn = DateTimeHelper.UtcNow;

            await _context.SaveChangesAsync();
            return Ok(new { success = true, message = "Menu deleted successfully!" });
        }
    }
}