using HemFoundation.Services.TeacherMcq;
using Microsoft.AspNetCore.Mvc;

namespace HemFoundation.Controllers
{
    /// <summary>Pages for Teacher MCQ tests: the teacher's test manager and the student's "My MCQ tests".</summary>
    public class TeacherMcqController : Controller
    {
        private readonly TeacherMcqService _mcq;
        public TeacherMcqController(TeacherMcqService mcq) => _mcq = mcq;

        private bool LoggedIn => HttpContext.Session.GetString("IsAdminLoggedIn") == "true";
        private int UserId => HttpContext.Session.GetInt32("UserID") ?? 0;

        [HttpGet("Teacher/McqTests")]
        public async Task<IActionResult> Teacher()
        {
            if (!LoggedIn) return RedirectToAction("Index", "Home");
            if (await _mcq.TeacherAsync(UserId) == null)
                return View("~/Views/TeacherMcq/NoAccess.cshtml", "This page is for teacher accounts.");
            ViewBag.TableReady = await _mcq.TablesExistAsync();
            return View("~/Views/TeacherMcq/Teacher.cshtml");
        }

        [HttpGet("Student/McqTests")]
        public async Task<IActionResult> Student()
        {
            if (!LoggedIn) return RedirectToAction("Index", "Home");
            if (await _mcq.StudentAsync(UserId) == null)
                return View("~/Views/TeacherMcq/NoAccess.cshtml", "This page is for student accounts.");
            ViewBag.TableReady = await _mcq.TablesExistAsync();
            return View("~/Views/TeacherMcq/Student.cshtml");
        }
    }
}
