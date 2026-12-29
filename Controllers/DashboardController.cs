using HemFoundation.Data;
using HemFoundation.DTOs;
using HemFoundation.Models;
using HemFoundation.Models.DTOs;
using HemFoundation.Models.Entities;
using HemFoundation.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace HemFoundation.Controllers
{
    public class DashboardController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IFileStorageService _fileStorage;
        private readonly IConfiguration _configuration;

        public DashboardController(
            ApplicationDbContext context,
            IFileStorageService fileStorage,
            IConfiguration configuration)
        {
            _context = context;
            _fileStorage = fileStorage;
            _configuration = configuration;
        }

        private bool IsUserSessionValid()
        {
            var isLoggedIn = HttpContext.Session.GetString("IsAdminLoggedIn");
            return !string.IsNullOrEmpty(isLoggedIn) && isLoggedIn == "true";
        }

        private string FormatCentralFileUrl(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return string.Empty;

            string normalized = path.Replace("~", "").Replace("\\", "/").Trim();

            if (Uri.TryCreate(normalized, UriKind.Absolute, out _))
                return normalized;

            string baseUrl = _configuration["FileSettings:BaseUrl"] ?? string.Empty;
            if (string.IsNullOrWhiteSpace(baseUrl) &&
                Uri.TryCreate(_configuration["FileSettings:InHouseUploadUrl"], UriKind.Absolute, out var uploadUri))
            {
                baseUrl = $"{uploadUri.Scheme}://{uploadUri.Authority}";
            }

            if (string.IsNullOrWhiteSpace(baseUrl))
                return normalized;

            string trimmedBase = baseUrl.TrimEnd('/');
            string trimmedPath = normalized.TrimStart('/');

            // Route central storage folders to the in-house file server
            if (trimmedPath.StartsWith("Uploads/", StringComparison.OrdinalIgnoreCase) ||
                trimmedPath.StartsWith("Upload/", StringComparison.OrdinalIgnoreCase) ||
                trimmedPath.StartsWith("CourseMaterials/", StringComparison.OrdinalIgnoreCase) ||
                trimmedPath.StartsWith("Certificates/", StringComparison.OrdinalIgnoreCase))
            {
                return $"{trimmedBase}/{trimmedPath}";
            }

            return normalized;
        }

        [HttpGet("{portal}/Dashboard")]
        public async Task<IActionResult> Index(string portal)
        {
            if (!IsUserSessionValid())
            {
                return RedirectToAction("Index", "Home");
            }

            ViewData["PortalName"] = portal;
            string? userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? HttpContext.Session.GetString("UserId");

            if (!string.IsNullOrEmpty(portal) &&
                portal.Equals("school", StringComparison.OrdinalIgnoreCase))
            {
                SchoolProfileDetailsDto? institute = null;

                if (!string.IsNullOrEmpty(userId))
                {
                    var currentUser = await _context.Users
                        .AsNoTracking()
                        .FirstOrDefaultAsync(u => u.AspNetUserID == userId);

                    if (currentUser != null)
                    {
                        institute = await _context.SchoolProfileDetails
                            .AsNoTracking()
                            .FirstOrDefaultAsync(i => i.instituteid == currentUser.UserID);
                    }
                }

                if (institute != null)
                {
                    var instituteId = institute.instituteid;
                    var knowledgePartner = await _context.KnowledgePartnersList
                        .AsNoTracking()
                        .FirstOrDefaultAsync(k => k.InstituteID == instituteId && k.FileUrl != null);

                    bool alreadyUploaded = knowledgePartner != null;

                    ViewBag.instituteId = instituteId;
                    ViewBag.StudentsCount = institute.associatedstudents;
                    ViewBag.ActivetudentCount = institute.activestudents;
                    ViewBag.TeachersCount = institute.totalteachers;
                    ViewBag.ActiveTeacherCount = institute.activeteachers;
                    ViewBag.InstituteName = institute.institute_name;
                    ViewBag.hasUploadedLetter = alreadyUploaded;
                    ViewBag.PartnershipLetterPath = FormatCentralFileUrl(knowledgePartner?.FileUrl);
                }
                else
                {
                    ViewBag.StudentsCount = 0;
                    ViewBag.TeachersCount = 0;
                    ViewBag.VolunteersCount = 0;
                    ViewBag.InstituteName = "";
                    ViewBag.hasUploadedLetter = false;
                    ViewBag.PartnershipLetterPath = null;
                }
            }
            else if (!string.IsNullOrEmpty(portal) &&
                     portal.Equals("teacher", StringComparison.OrdinalIgnoreCase))
            {
                int? teacherId = HttpContext.Session.GetInt32("UserID");
                if (teacherId == null || teacherId <= 0)
                {
                    return RedirectToAction("Index", "Home");
                }

                var teacherDetails = await _context.ViewHfTeacherDetails
                    .AsNoTracking()
                    .FirstOrDefaultAsync(t => t.TeacherID == teacherId);

                if (teacherDetails == null)
                {
                    return NotFound("Teacher profile not found.");
                }
              

                var assignedStandards = !string.IsNullOrEmpty(teacherDetails.Standard)
                    ? teacherDetails.Standard.Split(',').Select(s => s.Trim()).ToList()
                    : new List<string>();

                int? instituteId = teacherDetails.InstituteID;

                int mcqCount = await _context.TeacherActivityLogs
                    .Where(log => log.TeacherID == teacherId)
                    .CountAsync();
                if (instituteId is null || assignedStandards.Count == 0)
                {
                    ViewBag.ActiveStudentsCount = 0;
                    ViewBag.TeacherName = $"{teacherDetails.FirstName} {teacherDetails.LastName}".Trim();
                    ViewBag.AssignedStandards = teacherDetails.Standard;
                    ViewBag.InstituteName = teacherDetails.InstituteName;
                    ViewBag.McqCount = mcqCount;
                    ViewBag.TotalStudentsCount = 0;
                    ViewBag.CertifiedStudentsCount = 0;
                    //return; // or return View(...) depending on method signature
                }
                else
                {
                    var allStudents = await _context.hf_view_studentsdetails
                    .AsNoTracking()
                    .Where(s => s.InstituteID == instituteId)
                    .ToListAsync();

                    // The teacher's students: same school and one of the teacher's standards
                    // ("6" or "6-A"). Active and certified are counted only among these
                    // students, so they can never be more than the total.
                    var myStudentIds = allStudents
                        .Where(s => assignedStandards.Contains(s.Standard) ||
                                    assignedStandards.Contains(s.Standard + "-" + s.Division))
                        .Select(s => s.StudentId)
                        .ToHashSet();

                    int totalStudentsCount = myStudentIds.Count;

                    var certifiedUserIds = await _context.ValueCertifications
                        .AsNoTracking()
                        .Where(vc => vc.InstituteID == instituteId)
                        .Select(vc => vc.UserId)
                        .Distinct()
                        .ToListAsync();

                    int certifiedStudentsCount = certifiedUserIds.Count(myStudentIds.Contains);

                    var activeIds = await _context.StudentActivityLogs
                        .AsNoTracking()
                        .Where(log => log.InstituteID == instituteId &&
                                      (log.ActivityType == null || log.ActivityType.ToLower() != "survey"))
                        .Select(log => log.StudentID)
                        .Distinct()
                        .ToListAsync();

                    int activeStudentsCount = activeIds.Count(myStudentIds.Contains);

                    ViewBag.ActiveStudentsCount = activeStudentsCount;
                    ViewBag.TeacherName = teacherDetails.FirstName + " " + teacherDetails.LastName;
                    ViewBag.AssignedStandards = teacherDetails.Standard;
                    ViewBag.InstituteName = teacherDetails.InstituteName;
                    ViewBag.McqCount = mcqCount;
                    ViewBag.TotalStudentsCount = totalStudentsCount;
                    ViewBag.CertifiedStudentsCount = certifiedStudentsCount;
                }

                
            }
            else if (!string.IsNullOrEmpty(portal) && portal.Equals("student", StringComparison.OrdinalIgnoreCase))
            {
                var student = await _context.Students
                    .AsNoTracking()
                    .FirstOrDefaultAsync(s => s.AspNetUserID == userId && s.IsActive);

                if (student != null)
                {
                    var standardMaster = await _context.StandardMasters
                        .AsNoTracking()
                        .FirstOrDefaultAsync(sm => sm.StandardName == student.Standard);
                    int standardId = standardMaster?.Id ?? 0;

                    int assignedCourses = await _context.StudentCourseMasters
                        .CountAsync(c => c.StandardId == standardId && c.IsActive);

                    ViewBag.StudentName = $"{student.FirstName} {student.LastName}";
                    ViewBag.StandardName = student.Standard;
                    ViewBag.StandardId = standardId;
                    ViewBag.AssignedCourses = assignedCourses;
                    ViewBag.CompletedModules = 0;
                    ViewBag.TotalMarks = 0;
                    ViewBag.CertificatesEarned = 0;
                }
                else
                {
                    ViewBag.StandardId = 0;
                    ViewBag.AssignedCourses = 0;
                }
            }

            return View("~/Views/Dashboard/Index.cshtml");
        }

        [HttpGet("Teacher/McqHub")]
        public async Task<IActionResult> McqHub()
        {
            if (!IsUserSessionValid())
            {
                return RedirectToAction("Index", "Home");
            }

            int? teacherId = HttpContext.Session.GetInt32("UserID");
            if (teacherId == null || teacherId <= 0)
            {
                return RedirectToAction("Index", "Home");
            }

            var quizStatusList = await _context.Database
                .SqlQuery<TeacherQuizHubDto>($"SELECT * FROM hf_sp_get_teacher_quiz_completion_status({teacherId})")
                .ToListAsync();

            return View("~/Views/Teacher/McqHub.cshtml", quizStatusList);
        }

        [HttpGet("Teacher/LoadCapacity/{id}")]
        public async Task<IActionResult> LoadCapacity(int id)
        {
            try
            {
                if (!IsUserSessionValid())
                {
                    return Unauthorized("Session expired. Please log in again.");
                }

                if (id <= 0)
                {
                    return BadRequest("Invalid CourseID.");
                }

                var mainTopic = await _context.Topics
                    .AsNoTracking()
                    .Where(t => t.CourseID == id && t.ParentTopicID == null)
                    .OrderBy(t => t.Order)
                    .FirstOrDefaultAsync();

                if (mainTopic == null)
                {
                    return BadRequest($"No main topic found for CourseID {id}.");
                }

                int topicsCount = await _context.Topics
                    .AsNoTracking()
                    .Where(t => t.CourseID == id && t.ParentTopicID == null)
                    .CountAsync();

                int subTopicsCount = await _context.Topics
                    .AsNoTracking()
                    .Where(t => t.CourseID == id && t.ParentTopicID == mainTopic.TopicID)
                    .CountAsync();

                var quizStatusList = await _context.Database
                    .SqlQuery<TeacherQuizHubDto>($"SELECT * FROM hf_sp_get_teacher_quiz_completion_status({id})")
                    .ToListAsync();

                string topicName = (mainTopic.TopicName ?? "").Trim();

                var matchedQuiz = quizStatusList.FirstOrDefault(x =>
                    string.Equals((x.name ?? "").Trim(), topicName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals((x.quizname ?? "").Trim(), topicName, StringComparison.OrdinalIgnoreCase));

                int? quizId = matchedQuiz?.quizid;

                ViewBag.QuizId = quizId;
                ViewBag.QuizName = matchedQuiz?.quizname;
                ViewBag.TopicsCount = topicsCount > 0 ? topicsCount : 1;
                ViewBag.SubTopicsCount = subTopicsCount > 0 ? subTopicsCount : 2;

                var viewModel = new CapacityViewModel
                {
                    Id = mainTopic.CourseID,
                    Name = mainTopic.TopicName ?? "Cognitive Capacity",
                    Description = mainTopic.Description ?? "Manage evaluations and interactive modules for this capacity.",
                    ImageUrl = !string.IsNullOrWhiteSpace(mainTopic.TrainerResource)
                        ? FormatCentralFileUrl(mainTopic.TrainerResource)
                        : "/images/default-course.png",
                    QuizId = quizId,
                    QuizName = matchedQuiz?.quizname
                };

                string firstWord = viewModel.Name?
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault()?
                    .ToLowerInvariant()
                    ?? "cognitive";

                string viewName = firstWord switch
                {
                    "cognitive" => "~/Views/Teacher/_Cognitive.cshtml",
                    "social" => "~/Views/Teacher/_Social.cshtml",
                    "ethical" => "~/Views/Teacher/_Ethical.cshtml",
                    "emotional" => "~/Views/Teacher/_Emotional.cshtml",
                    "life" => "~/Views/Teacher/_LifeSkills.cshtml",
                    _ => "~/Views/Teacher/_Cognitive.cshtml"
                };

                return PartialView(viewName, viewModel);
            }
            catch
            {
                return StatusCode(500, "Unable to load capacity module.");
            }
        }

        [HttpGet("details/{courseId}")]
        public async Task<IActionResult> GetCapacityDetails(int courseId)
        {
            try
            {
                if (!IsUserSessionValid())
                {
                    return Unauthorized(new { success = false, message = "Unauthorized." });
                }

                var mainTopic = await _context.Topics
                    .AsNoTracking()
                    .FirstOrDefaultAsync(t => t.CourseID == courseId && t.ParentTopicID == null);

                if (mainTopic == null)
                    return NotFound(new { success = false, message = "Topic not found" });

                var subTopicsList = await _context.Topics
                    .AsNoTracking()
                    .Where(t => t.CourseID == courseId && t.ParentTopicID == mainTopic.TopicID)
                    .ToListAsync();

                var subTopics = subTopicsList.Select(st => new
                {
                    id = st.TopicID,
                    subTopicName = st.TopicName ?? "Untitled Module",
                    videoLink = st.TrainerVideo ?? st.StudentVideo ?? "",
                    numberOfQuestions = st.NoOfQuestion ?? 0,
                    languageId = st.languageID ?? 1,
                    mcqThumbnail = !string.IsNullOrEmpty(st.TrainerExercise)
                        ? FormatCentralFileUrl(st.TrainerExercise)
                        : FormatCentralFileUrl(st.TrainerResource)
                }).ToList();

                int topicsCount = await _context.Topics.CountAsync(t => t.CourseID == courseId && t.ParentTopicID == null);
                int subTopicsCount = subTopics.Count;

                return Ok(new
                {
                    success = true,
                    courseRegId = courseId,
                    category = new { imageUrl = FormatCentralFileUrl(mainTopic.TrainerResource) },
                    counts = new { topicsCount, subTopicsCount },
                    subTopics = subTopics
                });
            }
            catch
            {
                return StatusCode(500, new { success = false, message = "Unable to load capacity details." });
            }
        }

        [HttpGet("Dashboard/DownloadSampleLetter")]
        public async Task<IActionResult> DownloadSampleLetter()
        {
            try
            {
                if (!IsUserSessionValid())
                {
                    return Unauthorized(new { success = false, message = "Unauthorized." });
                }

                string? filePath = _configuration["FileSettings:SamplePartnershipLetterPath"];
                if (string.IsNullOrWhiteSpace(filePath))
                {
                    return NotFound("Sample partnership letter path is not configured.");
                }

                var file = await _fileStorage.DownloadAsync(filePath);
                if (file == null || file.FileBytes == null || file.FileBytes.Length == 0)
                {
                    return NotFound("Sample partnership letter not found on central file server.");
                }

                return File(
                    file.FileBytes,
                    "application/pdf",
                    "Partnership_Letter.pdf"
                );
            }
            catch
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "Unable to download sample partnership letter."
                });
            }
        }
    }
}