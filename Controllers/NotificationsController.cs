using HemFoundation.Services.Notifications;
using Microsoft.AspNetCore.Mvc;

namespace HemFoundation.Controllers
{
    /// <summary>Pages: "All notifications" (anyone logged in) and "Manage notifications" (admin panel).</summary>
    [Route("Notifications")]
    public class NotificationsController : Controller
    {
        private readonly NotificationService _svc;
        public NotificationsController(NotificationService svc) => _svc = svc;

        [HttpGet("")]
        [HttpGet("Index")]
        public async Task<IActionResult> Index()
        {
            var me = NotificationViewer.From(HttpContext);
            if (!me.IsValid) return RedirectToAction("Index", "Home");
            ViewBag.Ready = await _svc.ReadyAsync();
            ViewBag.Layout = me.IsAdmin ? "~/Views/Shared/Layouts/_AdminLayout.cshtml" : "~/Views/Shared/Layouts/_TeacherLayout.cshtml";
            ViewBag.IsAdmin = me.IsAdmin;
            return View("~/Views/Notifications/Index.cshtml");
        }

        [HttpGet("Manage")]
        public async Task<IActionResult> Manage()
        {
            var me = NotificationViewer.From(HttpContext);
            if (!me.IsValid) return RedirectToAction("Index", "Home");
            if (!me.IsAdmin) return RedirectToAction("Index");
            ViewBag.Ready = await _svc.ReadyAsync();
            return View("~/Views/Notifications/Manage.cshtml");
        }
    }
}
