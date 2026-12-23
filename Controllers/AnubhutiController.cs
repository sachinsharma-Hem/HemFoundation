using HemFoundation.Data;
using HemFoundation.DTOs;
using HemFoundation.Models;
using HemFoundation.Models.Entities;
using HemFoundation.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Collections.Concurrent;
using System.Data;
using System.Security.Claims;

namespace HemFoundation.Controllers
{
    public class AnubhutiController : Controller
    {
        private readonly IConfiguration _configuration;
        private readonly string _connectionString;
        private readonly ApplicationDbContext _context;
        private readonly ExamBAL _examBAL;
        private readonly IFileStorageService _fileStorageService;

        public AnubhutiController(
            IConfiguration configuration,
            ApplicationDbContext context,
            ExamBAL examBAL,
            IFileStorageService fileStorageService)
        {
            _configuration = configuration;
            _context = context;
            _examBAL = examBAL;
            _fileStorageService = fileStorageService;
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new InvalidOperationException("DefaultConnection is not configured.");
        }

        [HttpGet]
        public async Task<IActionResult> ThirdIndex(int courseID, int practID)
        {
            int userId = 0;
            var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!string.IsNullOrEmpty(userIdClaim))
            {
                int.TryParse(userIdClaim, out userId);
            }
            if (userId == 0)
            {
                userId = HttpContext.Session.GetInt32("TempStudentID") ?? 1;
            }

            int languageId = HttpContext.Session.GetInt32("LanguageID") ?? 1;
            ViewBag.LanguageID = languageId;

            var courseName = await _context.Courses
                .Where(c => c.CourseID == courseID)
                .Select(c => c.CourseName)
                .FirstOrDefaultAsync();

            ViewBag.CourseName = courseName ?? "Unknown Course";

            string? practicalQuery = await _context.WJ_Practicals
                .Where(p => p.PracticalID == practID)
                .Select(p => p.Resources)
                .FirstOrDefaultAsync();

            List<WJ_Practical_ThumbnailView> pracs = new List<WJ_Practical_ThumbnailView>();
            if (!string.IsNullOrEmpty(practicalQuery) && practicalQuery != "NoFile")
            {
                pracs.Add(new WJ_Practical_ThumbnailView { Resources = practicalQuery });
            }
            ViewBag.Pracs = pracs;

            var resolvedAnbIds = _context.AnubhutiTransaction
                .Where(t => t.IsResolvedBy == userId)
                .Select(t => t.AnbID);

            var anubhutiList = await _context.AnubhutiMaster
                .Where(a => a.CourseID == courseID && a.AnbType == "Anubhuti2" && !resolvedAnbIds.Contains(a.AnbID))
                .ToListAsync();

            ViewData.Model = anubhutiList.Any() ? anubhutiList : string.Empty;
            ViewBag.CourseID = courseID;
            ViewBag.PracticleID = practID;

            return View();
        }

        [HttpPost]
        public async Task<JsonResult> SaveAnubhtiData([FromBody] AnubhutiSubmissionRequest request)
        {
            List<object> list = new List<object>();

            try
            {
                int studentId = 0;
                var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!string.IsNullOrEmpty(userIdClaim)) int.TryParse(userIdClaim, out studentId);
                if (studentId == 0) studentId = HttpContext.Session.GetInt32("TempStudentID") ?? 1;

                bool alreadySubmitted = await _context.WJ_PracticalSubmission
                    .AnyAsync(s => s.StudentID == studentId && s.PracticalID == request.PracID);

                if (alreadySubmitted)
                {
                    return Json(new { success = false, message = "You have already submitted this practical." });
                }

                if (request.cls_Anubhuti != null)
                {
                    foreach (var item in request.cls_Anubhuti)
                    {
                        var transaction = new AnubhutiTransaction
                        {
                            AnbID = item.AnbID,
                            IsResolvedBy = studentId
                        };

                        if (request.AnuType == "AN1")
                        {
                            transaction.Action1 = item.Action1;
                            transaction.Action2 = item.Action2;
                        }
                        else if (request.AnuType == "AN2")
                        {
                            transaction.Comments1 = item.Comments1;
                        }
                        else if (request.AnuType == "AN3")
                        {
                            transaction.Comments1 = item.Comments1;
                            transaction.Comments2 = item.Comments2;
                            transaction.Comments3 = item.Comments3;
                        }

                        _context.AnubhutiTransaction.Add(transaction);
                        await _context.SaveChangesAsync();
                        list.Add(0);
                    }
                }

                var submissionEntry = new WJ_PracticalSubmission
                {
                    StudentID = studentId,
                    PracticalID = request.PracID,
                    Status = "Approve",
                    Remarks = "yes",
                    CreatedDate = DateTime.Now
                };

                _context.WJ_PracticalSubmission.Add(submissionEntry);
                await _context.SaveChangesAsync();

                return Json(list);
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> SecondIndex(int courseID, int practID)
        {
            int userId = HttpContext.Session.GetInt32("TempStudentID") ?? 1;
            int languageId = HttpContext.Session.GetInt32("LanguageID") ?? 1;

            try
            {
                ViewBag.LanguageID = languageId;

                var course = await _context.Courses
                    .Where(c => c.CourseID == courseID)
                    .Select(c => c.CourseName)
                    .FirstOrDefaultAsync();

                ViewBag.CourseName = course ?? "Unknown Course";

                string? practicalQuery = await _context.WJ_Practicals
                    .Where(p => p.PracticalID == practID)
                    .Select(p => p.Resources)
                    .FirstOrDefaultAsync();

                List<WJ_Practical_ThumbnailView> pracs = new List<WJ_Practical_ThumbnailView>();
                if (!string.IsNullOrEmpty(practicalQuery) && practicalQuery != "NoFile")
                {
                    pracs.Add(new WJ_Practical_ThumbnailView { Resources = practicalQuery });
                }
                ViewBag.Pracs = pracs;

                var resolvedAnbIds = _context.AnubhutiTransaction
                    .Where(t => t.IsResolvedBy == userId)
                    .Select(t => t.AnbID);

                var anubhutiList = await _context.AnubhutiMaster
                    .Where(a => a.CourseID == courseID && a.AnbType == "Anubhuti3" && !resolvedAnbIds.Contains(a.AnbID))
                    .ToListAsync();

                ViewData.Model = anubhutiList;
                ViewBag.CourseID = courseID;
                ViewBag.PracticleID = practID;
            }
            catch
            {
            }

            return View();
        }

        [HttpGet]
        public async Task<IActionResult> AnubhutiIndex(int courseID, int practID)
        {
            int userId = HttpContext.Session.GetInt32("TempStudentID") ?? 1;
            int languageId = HttpContext.Session.GetInt32("LanguageID") ?? 1;
            ViewBag.LanguageID = languageId;

            var courseName = await _context.Courses
                .Where(c => c.CourseID == courseID)
                .Select(c => c.CourseName)
                .FirstOrDefaultAsync();

            ViewBag.CourseName = courseName ?? "Unknown Course";

            string? practicalQuery = await _context.WJ_Practicals
                .Where(p => p.PracticalID == practID)
                .Select(p => p.Resources)
                .FirstOrDefaultAsync();

            List<WJ_Practical_ThumbnailView> pracs = new List<WJ_Practical_ThumbnailView>();
            if (!string.IsNullOrEmpty(practicalQuery) && practicalQuery != "NoFile")
            {
                pracs.Add(new WJ_Practical_ThumbnailView { Resources = practicalQuery });
            }

            var resolvedAnbIds = _context.AnubhutiTransaction
                .Where(t => t.IsResolvedBy == userId)
                .Select(t => t.AnbID);

            var imageQuestions = await _context.V_HF_Anubhuti_ImageQuestionBind
                .Where(q => q.CourseID == courseID && q.AnbType == "Anubhuti1" && !resolvedAnbIds.Contains(q.AnbID))
                .ToListAsync();

            List<AnubhutiModel> anubhutiList = new List<AnubhutiModel>();

            if (imageQuestions.Any())
            {
                foreach (var item in imageQuestions)
                {
                    string smileImage = item.Smile_Image != null ? $"data:image/jpeg;base64,{Convert.ToBase64String(item.Smile_Image)}" : string.Empty;
                    string sadImage = item.Sad_Image != null ? $"data:image/jpeg;base64,{Convert.ToBase64String(item.Sad_Image)}" : string.Empty;

                    anubhutiList.Add(new AnubhutiModel
                    {
                        AnbID = item.AnbID.ToString(),
                        CourseID = courseID.ToString(),
                        AnbType = item.AnbType,
                        AnbQuestion = item.AnbQuestion,
                        Smile_Image = smileImage,
                        Sad_Image = sadImage
                    });
                }

                ViewBag.Anubhutilist = anubhutiList;
                ViewBag.CourseID = courseID;
                ViewBag.PracticleID = practID;
            }
            else
            {
                ViewBag.CourseID = courseID;
                ViewBag.PracticleID = practID;
                ViewBag.Anubhutilist = null;
                TempData["Error"] = "Upcoming Task..";
            }

            return View(pracs);
        }
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> _uploadLocks = new();

        private static async Task<T> RunWithUploadLockAsync<T>(string key, Func<Task<T>> action)
        {
            var gate = _uploadLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync();
            try
            {
                return await action();
            }
            finally
            {
                gate.Release();
                // Optional: prune if gate.CurrentCount == 1 and unused, or keep bounded in production
            }
        }

        [HttpPost]
        public async Task<IActionResult> Creativity1(IFormFile UploadDoc, string CourseName, int PractID, bool IsReupload = false)
        {
            int? sessionUserId = HttpContext.Session.GetInt32("UserID");
            if (sessionUserId == null || sessionUserId <= 0)
            {
                return RedirectToAction("Login", "Account");
            }

            if (string.IsNullOrWhiteSpace(CourseName))
            {
                SetAlert("Alert", "Invalid course name.", "UseSweetAlert11SP");
                return RedirectToAction("ShowSweetAlert", "Exam");
            }

            if (UploadDoc == null || UploadDoc.Length == 0)
            {
                SetAlert("Alert", "Please Select at least one file.", "UseSweetAlert11SP");
                return RedirectToAction("ShowSweetAlert", "Exam");
            }

            string extension = Path.GetExtension(UploadDoc.FileName).ToLowerInvariant();
            if (!IsExtensionAllowed(extension))
            {
                SetAlert("Alert", "Only .jpg, .jpeg, .png, .txt, and .pdf extension files are allowed to upload.", "UseSweetAlert5SP");
                return RedirectToAction("ShowSweetAlert", "Exam");
            }

            int userID = sessionUserId.Value;
            string courseName = CourseName.Trim();
            string lockKey = $"Creativity1:{userID}:{courseName.ToLowerInvariant()}";

            return await RunWithUploadLockAsync(lockKey, async () =>
            {
                try
                {
                    bool hasAlreadyUploaded = false;
                    int existingId = 0;
                    string? existingFileLink = null;
                    string firstName = "";
                    string lastName = "";
                    int instituteID = 0;
                    int courseID = 1;

                    await using (var conn = new NpgsqlConnection(_connectionString))
                    {
                        await conn.OpenAsync();

                        // 1. Check if already uploaded (inside lock so concurrent requests serialize)
                        await using (var cmd = new NpgsqlCommand(
                            "SELECT id, filelink FROM hf_uploadanubhuti WHERE iscreatedby = @UserID AND coursename = @CourseName ORDER BY id DESC LIMIT 1", conn))
                        {
                            cmd.Parameters.AddWithValue("@UserID", userID);
                            cmd.Parameters.AddWithValue("@CourseName", courseName);
                            await using var rd = await cmd.ExecuteReaderAsync();
                            if (await rd.ReadAsync())
                            {
                                hasAlreadyUploaded = true;
                                existingId = rd.GetInt32(0);
                                existingFileLink = rd.IsDBNull(1) ? null : rd.GetString(1);
                            }
                        }

                        if (hasAlreadyUploaded && !IsReupload)
                        {
                            SetAlert("Thanks", "You have already uploaded", "UseSweetAlert6SP");
                            return RedirectToAction("ShowSweetAlert", "Exam");
                        }

                        // 2. Fetch User First Name & Last Name
                        await using (var cmd = new NpgsqlCommand(
                            "SELECT firstname, lastname FROM users WHERE userid = @UserID", conn))
                        {
                            cmd.Parameters.AddWithValue("@UserID", userID);
                            await using var reader = await cmd.ExecuteReaderAsync();
                            if (await reader.ReadAsync())
                            {
                                firstName = reader["firstname"]?.ToString() ?? "";
                                lastName = reader["lastname"]?.ToString() ?? "";
                            }
                        }

                        // 3. Fetch CourseID
                        await using (var cmd = new NpgsqlCommand(
                            "SELECT courseid FROM courses WHERE coursename = @CourseName LIMIT 1", conn))
                        {
                            cmd.Parameters.AddWithValue("@CourseName", courseName);
                            var courseIdResult = await cmd.ExecuteScalarAsync();
                            if (courseIdResult != null && int.TryParse(courseIdResult.ToString(), out int cId))
                            {
                                courseID = cId;
                            }
                        }

                        // 4. Fetch Institute ID if applicable
                        await using (var cmd = new NpgsqlCommand(
                            "SELECT instituteid FROM wj_studentassociates WHERE studentid = @StudentID", conn))
                        {
                            cmd.Parameters.AddWithValue("@StudentID", userID);
                            var resultVal = await cmd.ExecuteScalarAsync();
                            if (resultVal != null && int.TryParse(resultVal.ToString(), out int instId))
                            {
                                instituteID = instId;
                            }
                        }
                    }

                    string dynamicFolderPath = instituteID != 0
                        ? $"Uploads/Anubhuti/{instituteID}/{userID}"
                        : $"Uploads/Anubhuti/{userID}";

                    var uploadResult = await _fileStorageService.UploadAsync(UploadDoc, dynamicFolderPath);
                    if (uploadResult == null || !uploadResult.success || string.IsNullOrWhiteSpace(uploadResult.filePath))
                    {
                        throw new InvalidOperationException("File upload to storage failed.");
                    }

                    if (hasAlreadyUploaded && existingId > 0)
                    {
                        await using (var conn = new NpgsqlConnection(_connectionString))
                        {
                            await conn.OpenAsync();
                            await using var cmd = new NpgsqlCommand(
                                "UPDATE hf_uploadanubhuti SET filelink = @FileLink, filename = @FileName WHERE id = @Id", conn);
                            cmd.Parameters.AddWithValue("@FileLink", uploadResult.filePath);
                            cmd.Parameters.AddWithValue("@FileName", (object?)uploadResult.fileName ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@Id", existingId);
                            await cmd.ExecuteNonQueryAsync();
                        }

                        await HemFoundation.Services.Pbl.PblReuploadLog.LogAsync(
                            _connectionString, null, HemFoundation.Services.Pbl.PblReuploadLog.Family, existingId,
                            instituteID == 0 ? null : instituteID, userID, userID, existingFileLink, uploadResult.filePath);

                        TempData["UseSweetAlert6SP"] = true;
                        TempData["SweetAlertTitle"] = "Success";
                        TempData["SweetAlertMessage"] = "Your file is uploaded again. It will be evaluated again.";
                        TempData["SweetAlertType"] = "success";
                        return RedirectToAction("ShowSweetAlert", "Exam");
                    }

                    byte[] bytes = [];
                    await using (var conn = new NpgsqlConnection(_connectionString))
                    {
                        await conn.OpenAsync();
                        await using var cmd = new NpgsqlCommand(
                            "CALL public.sp_saveuplodedfiles(@p_courseid, @p_practicalid, @p_uploadedfiles, @p_iscreatedby, @p_filename, @p_filelink, @p_fileextension, @p_firstname, @p_lastname, @p_coursename)",
                            conn);

                        ConfigureNpgsqlParameterswithpracticalID(
                            cmd, courseID, bytes, userID, firstName, lastName, courseName,
                            uploadResult.fileName, uploadResult.filePath, extension, PractID);

                        int result = await cmd.ExecuteNonQueryAsync();
                        SetSuccessSweetAlert(result);

                        return RedirectToAction("ShowSweetAlert", "Exam");
                    }
                }
                catch (InvalidOperationException ex)
                {
                    TempData["Error"] = ex.Message;
                    SetAlert("Alert", ex.Message, "UseSweetAlert5SP");
                    return RedirectToAction("ShowSweetAlert", "Exam");
                }
                catch
                {
                    TempData["Error"] = "Upload failed. Please try again.";
                    SetAlert("Alert", "Unable to upload your file right now. Please try again.", "UseSweetAlert11SP");
                    return RedirectToAction("ShowSweetAlert", "Exam");
                }
            });
        }


        [HttpPost]
        public async Task<IActionResult> IndividualCreativity1(IFormFile UploadDoc, string CourseName, int PractID, bool IsReupload = false)
        {
            int? sessionUserId = HttpContext.Session.GetInt32("UserID");
            if (sessionUserId == null || sessionUserId <= 0)
            {
                return RedirectToAction("Login", "Account");
            }

            if (string.IsNullOrWhiteSpace(CourseName))
            {
                SetAlert("Alert", "Invalid course name.", "UseSweetAlert11SP");
                return RedirectToAction("ShowSweetAlert", "Exam");
            }

            if (UploadDoc == null || UploadDoc.Length == 0)
            {
                SetAlert("Alert", "Please Select at least one file.", "UseSweetAlert11SP");
                return RedirectToAction("ShowSweetAlert", "Exam");
            }

            string extension = Path.GetExtension(UploadDoc.FileName).ToLowerInvariant();
            if (!IsExtensionAllowed(extension))
            {
                SetAlert("Alert", "Only .jpg, .jpeg, .png, .txt, and .pdf extension files are allowed to upload.", "UseSweetAlert5SP");
                return RedirectToAction("ShowSweetAlert", "Exam");
            }

            int userID = sessionUserId.Value;
            string courseName = CourseName.Trim();
            string lockKey = $"IndividualCreativity1:{userID}:{courseName.ToLowerInvariant()}";

            return await RunWithUploadLockAsync(lockKey, async () =>
            {
                try
                {
                    bool hasAlreadyUploaded = false;
                    int existingId = 0;
                    string? existingFileLink = null;
                    string firstName = "";
                    string lastName = "";
                    int instituteID = 0;
                    int courseID = 1;

                    await using (var conn = new NpgsqlConnection(_connectionString))
                    {
                        await conn.OpenAsync();

                        // 1. Check if already uploaded (inside lock so concurrent requests serialize)
                        // A student who already uploaded can upload again (files lost on the server):
                        // the same row gets the new file and Project Evaluation highlights it.
                        await using (var cmd = new NpgsqlCommand(
                            "SELECT id, filelink FROM hf_tbl_uploadindividualproject WHERE iscreatedby = @UserID AND coursename = @CourseName ORDER BY id DESC LIMIT 1", conn))
                        {
                            cmd.Parameters.AddWithValue("@UserID", userID);
                            cmd.Parameters.AddWithValue("@CourseName", courseName);
                            await using var rd = await cmd.ExecuteReaderAsync();
                            if (await rd.ReadAsync())
                            {
                                hasAlreadyUploaded = true;
                                existingId = rd.GetInt32(0);
                                existingFileLink = rd.IsDBNull(1) ? null : rd.GetString(1);
                            }
                        }

                        if (hasAlreadyUploaded && !IsReupload)
                        {
                            SetAlert("Thanks", "You have already uploaded", "UseSweetAlert6SP");
                            return RedirectToAction("ShowSweetAlert", "Exam");
                        }

                        // 2. Fetch CourseID
                        await using (var cmd = new NpgsqlCommand(
                            "SELECT courseid FROM courses WHERE coursename = @CourseName LIMIT 1", conn))
                        {
                            cmd.Parameters.AddWithValue("@CourseName", courseName);
                            var courseIdResult = await cmd.ExecuteScalarAsync();
                            if (courseIdResult != null && int.TryParse(courseIdResult.ToString(), out int cId))
                            {
                                courseID = cId;
                            }
                        }

                        // 3. Fetch User First Name & Last Name
                        await using (var cmd = new NpgsqlCommand(
                            "SELECT firstname, lastname FROM users WHERE userid = @UserID", conn))
                        {
                            cmd.Parameters.AddWithValue("@UserID", userID);
                            await using var reader = await cmd.ExecuteReaderAsync();
                            if (await reader.ReadAsync())
                            {
                                firstName = reader["firstname"]?.ToString() ?? "";
                                lastName = reader["lastname"]?.ToString() ?? "";
                            }
                        }

                        // 4. Fetch Institute ID if applicable
                        await using (var cmd = new NpgsqlCommand(
                            "SELECT instituteid FROM wj_studentassociates WHERE studentid = @StudentID", conn))
                        {
                            cmd.Parameters.AddWithValue("@StudentID", userID);
                            var resultVal = await cmd.ExecuteScalarAsync();
                            if (resultVal != null && int.TryParse(resultVal.ToString(), out int instId))
                            {
                                instituteID = instId;
                            }
                        }
                    }

                    string dynamicFolderPath = instituteID != 0
                        ? $"Uploads/IndividualProject/{instituteID}/{userID}"
                        : $"Uploads/IndividualProject/{userID}";

                    // Upload via hardened InHouseFileStorageService
                    var uploadResult = await _fileStorageService.UploadAsync(UploadDoc, dynamicFolderPath);
                    if (uploadResult == null || !uploadResult.success || string.IsNullOrWhiteSpace(uploadResult.filePath))
                    {
                        throw new InvalidOperationException("File upload to storage failed.");
                    }

                    if (hasAlreadyUploaded && existingId > 0)
                    {
                        await using (var conn = new NpgsqlConnection(_connectionString))
                        {
                            await conn.OpenAsync();
                            await using var cmd = new NpgsqlCommand(
                                "UPDATE hf_tbl_uploadindividualproject SET filelink = @FileLink, filename = @FileName WHERE id = @Id", conn);
                            cmd.Parameters.AddWithValue("@FileLink", uploadResult.filePath);
                            cmd.Parameters.AddWithValue("@FileName", (object?)uploadResult.fileName ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@Id", existingId);
                            await cmd.ExecuteNonQueryAsync();
                        }

                        await HemFoundation.Services.Pbl.PblReuploadLog.LogAsync(
                            _connectionString, null, HemFoundation.Services.Pbl.PblReuploadLog.Individual, existingId,
                            instituteID == 0 ? null : instituteID, userID, userID, existingFileLink, uploadResult.filePath);

                        TempData["UseSweetAlertSP"] = true;
                        TempData["SweetAlertTitle"] = "Success";
                        TempData["SweetAlertMessage"] = "Your file is uploaded again. It will be evaluated again.";
                        TempData["SweetAlertType"] = "success";
                        return RedirectToAction("ShowSweetAlert", "Exam");
                    }

                    byte[] bytes = [];
                    await using (var conn = new NpgsqlConnection(_connectionString))
                    {
                        await conn.OpenAsync();
                        await using var cmd = new NpgsqlCommand(
                            "CALL public.hf_sp_saveindividualuplodedfiles(@p_courseid, @p_uploadedfiles, @p_iscreatedby, @p_filename, @p_filelink, @p_fileextension, @p_firstname, @p_lastname, @p_coursename, @p_practicalid)",
                            conn);

                        ConfigureNpgsqlParameterswithpracticalID(
                            cmd, courseID, bytes, userID, firstName, lastName, courseName,
                            uploadResult.fileName, uploadResult.filePath, extension, PractID);

                        int result = await cmd.ExecuteNonQueryAsync();
                        SetSuccessSweetAlertSP(result);

                        return RedirectToAction("ShowSweetAlert", "Exam");
                    }
                }
                catch (InvalidOperationException ex)
                {
                    TempData["Error"] = ex.Message;
                    SetAlert("Alert", ex.Message, "UseSweetAlert5SP");
                    return RedirectToAction("ShowSweetAlert", "Exam");
                }
                catch
                {
                    TempData["Error"] = "Upload failed. Please try again.";
                    SetAlert("Alert", "Unable to upload your file right now. Please try again.", "UseSweetAlert11SP");
                    return RedirectToAction("ShowSweetAlert", "Exam");
                }
            });
        }

        private static bool IsExtensionAllowed(string extension)
        {
            string[] allowedExtensions = [".jpg", ".jpeg", ".png", ".txt", ".pdf"];
            return allowedExtensions.Contains(extension);
        }

        private void ConfigureNpgsqlParameterswithpracticalID(
            NpgsqlCommand cmd,
            int courseID,
            byte[] bytes,
            int userID,
            string firstName,
            string lastName,
            string courseName,
            string fileName,
            string filePath,
            string extension,
            int practicalID)
        {
            cmd.CommandType = CommandType.Text;
            cmd.Parameters.AddWithValue("@p_courseid", courseID);
            cmd.Parameters.AddWithValue("@p_practicalid", practicalID);
            cmd.Parameters.AddWithValue("@p_uploadedfiles", bytes);
            cmd.Parameters.AddWithValue("@p_iscreatedby", userID);
            cmd.Parameters.AddWithValue("@p_filename", fileName);
            cmd.Parameters.AddWithValue("@p_filelink", filePath);
            cmd.Parameters.AddWithValue("@p_fileextension", extension);
            cmd.Parameters.AddWithValue("@p_firstname", firstName ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("@p_lastname", lastName ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("@p_coursename", courseName);
        }

        private void SetSuccessSweetAlert(int result)
        {
            TempData["UseSweetAlert6SP"] = true;
            TempData["SweetAlertTitle"] = "Success";
            TempData["SweetAlertMessage"] = "Congratulations! Successfully Upload File.";
            TempData["SweetAlertType"] = "success";
        }

        private void SetSuccessSweetAlertSP(int result)
        {
            TempData["UseSweetAlertSP"] = true;
            TempData["SweetAlertTitle"] = "Success";
            TempData["SweetAlertMessage"] = "Congratulations! Successfully Upload File.";
            TempData["SweetAlertType"] = "success";
        }

        private void SetAlert(string title, string message, string flagKey)
        {
            TempData[flagKey] = true;
            TempData["SweetAlertTitle"] = title;
            TempData["SweetAlertMessage"] = message;
            TempData["SweetAlertType"] = title;
        }
    }

    public class AnubhutiSubmissionRequest
    {
        public string AnuType { get; set; }
        public int PracID { get; set; }
        public int CourseID { get; set; }
        public Cls_Anubhuti[] cls_Anubhuti { get; set; }
    }

    public class Cls_Anubhuti
    {
        public int AnbID { get; set; }
        public string Action1 { get; set; }
        public string Action2 { get; set; }
        public string Comments1 { get; set; }
        public string Comments2 { get; set; }
        public string Comments3 { get; set; }
    }
}