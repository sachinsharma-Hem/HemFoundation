using Microsoft.AspNetCore.Mvc;

namespace HemFoundation.Controllers
{
    /// <summary>Admin → Site Settings page (home page content, app videos, school names).</summary>
    [Route("sitesettings")]
    [HemFoundation.Filters.AdminPanelPage]
    public class SiteSettingsController : Controller
    {
        [HttpGet("")]
        [HttpGet("index")]
        public IActionResult Index()
        {
            if (HttpContext.Session.GetString("IsAdminLoggedIn") != "true")
                return RedirectToAction("Index", "Home");
            return View();
        }
    }
}
