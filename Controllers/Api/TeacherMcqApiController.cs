using HemFoundation.Services.Notifications;
using HemFoundation.Services.TeacherMcq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using static HemFoundation.Services.TeacherMcq.TeacherMcqService;

namespace HemFoundation.Controllers.Api
{
    /// <summary>
    /// Teacher MCQ tests. /api/teacher-mcq/teacher/* for the logged-in teacher (view_hf_teacher_details),
    /// /api/teacher-mcq/student/* for the logged-in student (hf_view_studentsdetails).
    /// </summary>
    [Route("api/teacher-mcq")]
    [ApiController]
    public class TeacherMcqApiController : ControllerBase, IAsyncActionFilter
    {
        private readonly TeacherMcqService _mcq;
        private readonly NotificationService _notify;
        private readonly ILogger<TeacherMcqApiController> _logger;
        private TeacherInfo? _teacher;
        private StudentInfo? _student;

        public TeacherMcqApiController(TeacherMcqService mcq, NotificationService notify, ILogger<TeacherMcqApiController> logger)
        {
            _mcq = mcq;
            _notify = notify;
            _logger = logger;
        }

        private IActionResult Fail(int status, string message) => StatusCode(status, new { success = false, message });

        [NonAction]
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var s = HttpContext.Session;
            if (s.GetString("IsAdminLoggedIn") != "true") { context.Result = Fail(401, "Your session has expired. Please log in again."); return; }
            if (!HttpMethods.IsGet(Request.Method) && !Request.Headers.ContainsKey("X-Requested-With")) { context.Result = Fail(400, "Invalid request."); return; }
            try
            {
                if (!await _mcq.TablesExistAsync()) { context.Result = Fail(503, "Teacher MCQ is not set up yet. Run Data/Scripts/RunOnce_TeacherMcq_2026_12_04.sql."); return; }
                int userId = s.GetInt32("UserID") ?? 0;
                string path = Request.Path.Value ?? "";
                if (path.Contains("/teacher-mcq/teacher", StringComparison.OrdinalIgnoreCase))
                {
                    _teacher = await _mcq.TeacherAsync(userId);
                    if (_teacher == null) { context.Result = Fail(403, "This is available to teacher accounts."); return; }
                }
                else
                {
                    _student = await _mcq.StudentAsync(userId);
                    if (_student == null) { context.Result = Fail(403, "This is available to student accounts."); return; }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Teacher MCQ access check failed");
                context.Result = Fail(500, "Something went wrong. Please try again.");
                return;
            }
            await next();
        }

        private async Task<IActionResult> Run(Func<Task<IActionResult>> work)
        {
            try { return await work(); }
            catch (McqException ex) { return Fail(400, ex.Message); }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Teacher MCQ API error");
                var env = HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>();
                return Fail(500, env.IsDevelopment() ? "Server error: " + ex.GetBaseException().Message : "Something went wrong. Please try again.");
            }
        }

        private static string Status(AssignmentRow a, DateTime now) =>
            a.SubmittedDate != null ? "submitted"
            : !a.IsActive ? "closed"
            : a.DueDate != null && a.DueDate < now ? "overdue"
            : "pending";

        // =====================================================================
        // Teacher
        // =====================================================================
        [HttpGet("teacher/context")]
        public Task<IActionResult> TeacherContext() => Run(async () => Ok(new
        {
            success = true,
            teacher = new { name = _teacher!.Name, school = _teacher.InstituteName, standards = _teacher.Standard },
            classes = await _mcq.ClassesAsync(_teacher),
            maxQuestions = MaxQuestions
        }));

        [HttpGet("teacher/bank/sets")]
        public Task<IActionResult> BankSets(string? q) => Run(async () =>
            Ok(new { success = true, sets = await _mcq.BankSetsAsync(q) }));

        [HttpGet("teacher/bank/sets/{setId:int}/questions")]
        public Task<IActionResult> BankQuestions(int setId) => Run(async () =>
            Ok(new { success = true, questions = await _mcq.BankQuestionsAsync(setId) }));

        [HttpGet("teacher/students")]
        public Task<IActionResult> Students(string? standard, string? division) => Run(async () =>
        {
            if (string.IsNullOrWhiteSpace(standard)) return Fail(400, "Please choose a standard.");
            var list = await _mcq.ClassStudentsAsync(_teacher!, standard, division);
            return Ok(new
            {
                success = true,
                students = list.Select(s => new { id = s.StudentId, name = s.Name, rollNo = s.RollNo, division = s.Division })
            });
        });

        [HttpPost("teacher/assignments")]
        public Task<IActionResult> Create([FromBody] NewAssignment model) => Run(async () =>
        {
            if (model == null) return Fail(400, "Invalid request.");
            var (id, studentIds) = await _mcq.CreateAsync(_teacher!, model);
            // notify the students (after the test is saved; event key = one notification per test)
            var a = await _mcq.AssignmentAsync(id);
            string due = a?.DueDate != null ? $" Last date: {a.DueDate:dd MMM yyyy}." : "";
            await _notify.TryPublishAsync(new NotificationRequest
            {
                Category = "mcq_assigned",
                EventKey = $"mcq-assigned:{id}",
                Title = $"New MCQ test: {a?.Title ?? model.Title}",
                Message = $"{_teacher!.Name} assigned you an MCQ test \"{a?.Title ?? model.Title}\" ({a?.QuestionCount} questions, {a?.TotalMarks} marks).{due} Tap to start.",
                Link = $"/Student/McqTests?open={id}",
                Targets = studentIds.Select(sid => NotificationTarget.Student(sid)).ToList(),
                CreatedByKind = NotificationViewer.User,
                CreatedById = _teacher.TeacherId,
                CreatedByName = _teacher.Name
            });
            return Ok(new { success = true, id, message = "The test has been assigned." });
        });

        [HttpGet("teacher/assignments")]
        public Task<IActionResult> TeacherAssignments() => Run(async () =>
        {
            var list = await _mcq.TeacherAssignmentsAsync(_teacher!.TeacherId);
            var points = await _mcq.TeacherPointsAsync(_teacher.TeacherId);
            return Ok(new
            {
                success = true,
                assignments = list,
                summary = new
                {
                    tests = list.Count,
                    active = list.Count(a => a.IsActive),
                    submissions = list.Sum(a => a.SubmittedCount),
                    students = points.Count,
                    points = points.Sum(p => p.Points)
                }
            });
        });

        [HttpGet("teacher/assignments/{id:int}")]
        public Task<IActionResult> TeacherAssignment(int id) => Run(async () =>
        {
            var a = await _mcq.AssignmentAsync(id);
            if (a == null || a.TeacherId != _teacher!.TeacherId) return Fail(404, "Test not found.");
            return Ok(new
            {
                success = true,
                assignment = a,
                questions = await _mcq.QuestionsAsync(id, withAnswers: true),
                results = await _mcq.ResultsAsync(id)
            });
        });

        public class ActiveIn { public bool Active { get; set; } }

        [HttpPost("teacher/assignments/{id:int}/active")]
        public Task<IActionResult> SetActive(int id, [FromBody] ActiveIn body) => Run(async () =>
        {
            var a = await _mcq.AssignmentAsync(id);
            if (a == null || a.TeacherId != _teacher!.TeacherId) return Fail(404, "Test not found.");
            await _mcq.SetActiveAsync(id, body?.Active ?? false);
            return Ok(new { success = true, message = body?.Active == true ? "The test is open again for students." : "The test is closed. Students can no longer take it." });
        });

        [HttpGet("teacher/points")]
        public Task<IActionResult> TeacherPoints() => Run(async () =>
            Ok(new { success = true, students = await _mcq.TeacherPointsAsync(_teacher!.TeacherId) }));

        // =====================================================================
        // Student
        // =====================================================================
        [HttpGet("student/assignments")]
        public Task<IActionResult> StudentAssignments() => Run(async () =>
        {
            var now = NowIst();
            var list = await _mcq.StudentAssignmentsAsync(_student!);
            var (points, max, tests) = await _mcq.StudentPointsAsync(_student!.StudentId);
            return Ok(new
            {
                success = true,
                student = new { name = _student.Name, standard = _student.Standard, division = _student.Division },
                serverTime = now,
                summary = new
                {
                    points,
                    maxPoints = max,
                    completed = tests,
                    pending = list.Count(a => Status(a, now) == "pending")
                },
                assignments = list.Select(a => new
                {
                    a.Id, a.Title, a.Instructions, a.TeacherName, a.DueDate, a.QuestionCount, a.TotalMarks,
                    a.Score, a.CorrectCount, a.SubmittedDate, a.CreatedDate,
                    status = Status(a, now)
                })
            });
        });

        [HttpGet("student/summary")]
        public Task<IActionResult> StudentSummary() => Run(async () =>
        {
            var now = NowIst();
            var list = await _mcq.StudentAssignmentsAsync(_student!);
            var (points, max, tests) = await _mcq.StudentPointsAsync(_student!.StudentId);
            return Ok(new { success = true, points, maxPoints = max, completed = tests, pending = list.Count(a => Status(a, now) == "pending") });
        });

        [HttpGet("student/assignments/{id:int}")]
        public Task<IActionResult> StudentAssignment(int id) => Run(async () =>
        {
            var now = NowIst();
            var a = (await _mcq.StudentAssignmentsAsync(_student!)).FirstOrDefault(x => x.Id == id);
            if (a == null) return Fail(404, "This test is not assigned to you.");
            string status = Status(a, now);
            bool review = status == "submitted";
            bool reveal = review && a.ShowAnswers;
            var questions = await _mcq.QuestionsAsync(id, withAnswers: reveal);
            var mine = review ? await _mcq.StudentAnswersAsync(id, _student!.StudentId) : new();
            return Ok(new
            {
                success = true,
                serverTime = now,
                assignment = new
                {
                    a.Id, a.Title, a.Instructions, a.TeacherName, a.DueDate, a.QuestionCount, a.TotalMarks,
                    a.Score, a.CorrectCount, a.SubmittedDate, a.ShowAnswers, status
                },
                questions = questions.Select(q => new
                {
                    q.Id, q.Text, q.Marks,
                    explanation = reveal ? q.Explanation : null,
                    options = q.Options.Select(o => new { o.Id, o.Text, isCorrect = reveal ? o.IsCorrect : (bool?)null }),
                    selected = mine.TryGetValue(q.Id, out var ans) ? ans.OptionId : null
                })
            });
        });

        public class SubmitIn
        {
            public List<AnswerIn>? Answers { get; set; }
            public DateTime? StartedAt { get; set; }
        }

        [HttpPost("student/assignments/{id:int}/submit")]
        public Task<IActionResult> Submit(int id, [FromBody] SubmitIn body) => Run(async () =>
        {
            var now = NowIst();
            var a = (await _mcq.StudentAssignmentsAsync(_student!)).FirstOrDefault(x => x.Id == id);
            if (a == null) return Fail(404, "This test is not assigned to you.");
            switch (Status(a, now))
            {
                case "submitted": return Fail(400, "You have already submitted this test.");
                case "closed": return Fail(400, "Your teacher has closed this test.");
                case "overdue": return Fail(400, "The last date for this test has passed.");
            }
            var r = await _mcq.SubmitAsync(id, _student!.StudentId, body?.Answers ?? new(), body?.StartedAt);
            // tell the teacher (once per student and test)
            string cls = string.Join("-", new[] { _student.Standard, _student.Division }.Where(x => !string.IsNullOrWhiteSpace(x)));
            await _notify.TryPublishAsync(new NotificationRequest
            {
                Category = "mcq_submitted",
                EventKey = $"mcq-submitted:{id}:{_student.StudentId}",
                Title = $"{_student.Name} submitted \"{a.Title}\"",
                Message = $"{_student.Name}{(cls.Length > 0 ? $" (Std {cls}{(string.IsNullOrWhiteSpace(_student.RollNo) ? "" : ", Roll " + _student.RollNo)})" : "")} completed the MCQ test \"{a.Title}\" and scored {r.Score} out of {r.Total} ({r.Correct} of {r.Count} correct).",
                Link = $"/Teacher/McqTests?open={id}",
                Targets = new() { NotificationTarget.User(a.TeacherId) },
                CreatedByKind = NotificationViewer.User,
                CreatedById = _student.StudentId,
                CreatedByName = _student.Name
            });
            return Ok(new
            {
                success = true,
                score = r.Score, total = r.Total, correct = r.Correct, count = r.Count,
                message = $"Submitted. You scored {r.Score} out of {r.Total}."
            });
        });
    }
}
