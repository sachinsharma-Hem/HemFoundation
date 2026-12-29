using ClosedXML.Excel;
using Dapper;
using DocumentFormat.OpenXml.ExtendedProperties;
using DocumentFormat.OpenXml.InkML;
using HemFoundation.Data;
using HemFoundation.DTOs;
using HemFoundation.Models;
using HemFoundation.Models.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Build.Framework;
using Microsoft.EntityFrameworkCore;
using Npgsql; // Changed from Microsoft.Data.SqlClient to Npgsql for PostgreSQL
using System.Collections.Generic;
using System.Data;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
namespace HemFoundation.Controllers
{
    public class LearnController : Controller
    {
        private readonly IConfiguration _configuration;
        private readonly string _connectionString;

        private readonly ApplicationDbContext _context;
        private readonly HemFoundation.Services.IFileStorageService _fileStorage;
        public LearnController(IConfiguration configuration, ApplicationDbContext context, HemFoundation.Services.IFileStorageService fileStorage)
        {
            _context = context;
            _fileStorage = fileStorage;
            _configuration = configuration;
            _connectionString = _configuration.GetConnectionString("DefaultConnection") ?? string.Empty;
        }

        public async Task<IActionResult> Index(int? id)
        {
            int? studentsID = id;

            // 1. Get the current logged-in user's actual database UserID from our session or claims
            int loggedInUserID = HttpContext.Session.GetInt32("UserID") ?? 0;


            // Fallback if session userID hasn't been cached yet
            if (loggedInUserID == 0)
            {
                var userIdClaim = User.FindFirstValue("UserID");
                if (int.TryParse(userIdClaim, out int parsedId))
                {
                    loggedInUserID = parsedId;
                    HttpContext.Session.SetInt32("UserID", loggedInUserID);
                }
            }

            // 2. Replicate your exact legacy mentor-switching logic
            if (id == null || id == 0)
            {
                // If no ID is passed in the query string, use the logged-in user's own ID
                HttpContext.Session.SetInt32("TempStudentID", loggedInUserID);
                studentsID = loggedInUserID;
                ViewBag.IsStudent = true;
            }
            else
            {
                // If a student ID is passed via query string (e.g., mentor viewing a student), store it
                HttpContext.Session.SetInt32("TempStudentID", id.Value);
                studentsID = id.Value;
                ViewBag.IsStudent = false;
            }

            List<MainCourseVM> mainCourses = new List<MainCourseVM>();

            try
            {
                // 3. Use NpgsqlConnection and NpgsqlCommand for PostgreSQL database queries
                using (NpgsqlConnection conn = new NpgsqlConnection(_connectionString))
                {
                    // Call the function as a table-valued query
                    using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT * FROM public.hf_sp_getstudentmaincourses(@UserID)", conn))
                    {
                        // Change CommandType to Text (default) since we are querying a function
                        cmd.CommandType = CommandType.Text;
                        cmd.Parameters.AddWithValue("@UserID", studentsID ?? (object)DBNull.Value);

                        await conn.OpenAsync();

                        using (NpgsqlDataReader rdr = await cmd.ExecuteReaderAsync())
                        {
                            while (await rdr.ReadAsync())
                            {
                                mainCourses.Add(new MainCourseVM
                                {
                                    MainCourseID = rdr.GetInt32(rdr.GetOrdinal("maincourseid")),
                                    MainCourseName = rdr.GetString(rdr.GetOrdinal("maincoursename")),
                                    OrderNo = rdr.GetInt32(rdr.GetOrdinal("orderno")),
                                    Status = rdr.GetString(rdr.GetOrdinal("status")),
                                    FeaturedImage = rdr.GetString(rdr.GetOrdinal("featuredimage")),
                                    MainCourseMarks = rdr.GetInt32(rdr.GetOrdinal("maincoursemarks")),
                                    GlobalAssigned = rdr.GetInt32(rdr.GetOrdinal("globalassigned")),
                                    GlobalCompleted = rdr.GetInt32(rdr.GetOrdinal("globalcompleted")),
                                    GlobalTotalMarks = rdr.GetInt32(rdr.GetOrdinal("globaltotalmarks")),
                                    CertifiedCount = rdr.GetInt32(rdr.GetOrdinal("certifiedcount"))
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // Log exception if necessary
            }

            return View(mainCourses);
        }

        [HttpGet]
        public JsonResult GetCourses(int mainCourseId)
        {
            // Safely retrieve user ID using ASP.NET Core ISession extension methods
            int currentUserId = 1;

            int? tempStudentId = HttpContext?.Session?.GetInt32("TempStudentID");
            int? userId = HttpContext?.Session?.GetInt32("UserID");

            if (tempStudentId.HasValue)
            {
                currentUserId = tempStudentId.Value;
            }
            else if (userId.HasValue)
            {
                currentUserId = userId.Value;
            }

            try
            {
                // Connect via Npgsql to PostgreSQL
                using (IDbConnection db = new NpgsqlConnection(_connectionString))
                {
                    var courseDictionary = new Dictionary<int, CourseDetailVM>();

                    db.Query<CourseDetailVM, SqlRawRowVM, CourseDetailVM>(
                        "SELECT * FROM public.hf_sp_getdashboarddata(@MainCourseId, @UserId)",
                        (course, rawRow) =>
                        {
                            CourseDetailVM currentCourse;

                            if (!courseDictionary.TryGetValue(course.CourseID, out currentCourse))
                            {
                                currentCourse = course;
                                currentCourse.SqlRawRows = new List<SqlRawRowVM>();
                                courseDictionary.Add(currentCourse.CourseID, currentCourse);
                            }

                            if (rawRow != null && (rawRow.TopicID > 0 || !string.IsNullOrEmpty(rawRow.PracticalCode)))
                            {
                                currentCourse.SqlRawRows.Add(rawRow);
                            }

                            return currentCourse;
                        },
                        param: new { MainCourseId = mainCourseId, UserId = currentUserId },
                        splitOn: "QuizID",
                        commandType: CommandType.Text
                    );

                    return Json(courseDictionary.Values.ToList());
                }
            }
            catch (Exception ex)
            {
                return Json(new { success = false, error = ex.Message });
            }
        }

        [HttpGet]
        public IActionResult DownloadCertificate(int CourseID, int Quizid)
        {
            ViewBag.CourseID = CourseID;
            ViewBag.StudentID = HttpContext.Session.GetInt32("UserID") ?? 1;
            ViewBag.Quizid = Quizid;
            return View();
        }

        [HttpGet]
        public async Task<IActionResult> GetCertificateStatus(int courseId, int Quizid)
        {
            int studentId = HttpContext.Session.GetInt32("UserID") ?? 1;
            ViewBag.StudentID = HttpContext.Session.GetInt32("UserID") ?? 1;
            StudentCertificateModel model = new StudentCertificateModel();
            try
            {
                string base64ImageRepresentation = null;
                bool hasRow = false;

                // 1. Check if certificate record exists for the student
                using (var conn = new NpgsqlConnection(_connectionString))
                {
                    await conn.OpenAsync();
                    using (var cmd = new NpgsqlCommand("SELECT certificationno, firstname, lastname, standard, institutename, coursename, courseid, instituteid FROM wj_value_certification WHERE userid = @UserID AND courseid = @CourseID LIMIT 1", conn))
                    {
                        cmd.Parameters.AddWithValue("@UserID", studentId);
                        cmd.Parameters.AddWithValue("@CourseID", courseId);

                        using (var reader = await cmd.ExecuteReaderAsync())
                        {
                            if (await reader.ReadAsync())
                            {
                                hasRow = true;
                                model.CertificationNo = reader["certificationno"]?.ToString();
                                model.FirstName = reader["firstname"]?.ToString();
                                model.LastName = reader["lastname"]?.ToString();
                                model.Standard = reader["standard"]?.ToString();
                                model.InstituteName = reader["institutename"]?.ToString();
                                model.CourseName = reader["coursename"]?.ToString();
                                model.UserID = studentId;
                            }
                        }
                    }
                }

                if (hasRow)
                {
                    int instituteID = 0;
                    string mainCourseName = "";

                    using (var conn = new NpgsqlConnection(_connectionString))
                    {
                        await conn.OpenAsync();

                        // Get Main Course Name & ID details
                        using (var cmd = new NpgsqlCommand("SELECT maincoursename FROM view_wj_syllabus WHERE courseid = @CourseID LIMIT 1", conn))
                        {
                            cmd.Parameters.AddWithValue("@CourseID", courseId);
                            var res = await cmd.ExecuteScalarAsync();
                            mainCourseName = res?.ToString() ?? "";
                        }

                        using (var cmd = new NpgsqlCommand("SELECT instituteid FROM wj_value_certification WHERE userid = @UserID AND courseid = @CourseID LIMIT 1", conn))
                        {
                            cmd.Parameters.AddWithValue("@UserID", studentId);
                            cmd.Parameters.AddWithValue("@CourseID", courseId);
                            var res = await cmd.ExecuteScalarAsync();
                            if (res != null && int.TryParse(res.ToString(), out int instId))
                            {
                                instituteID = instId;
                            }
                        }
                    }

                    model.MainCourseName = mainCourseName;

                    // The certificate is drawn on the page from one common template
                    // (wwwroot/images/certificates), the value image and the school logo.
                    // Uploaded certificate designs are no longer needed.
                    model.CourseId = courseId;
                    model.InstituteId = instituteID;
                    try
                    {
                        // Std from the student's profile (the value image is picked for this standard too)
                        using var sconn = new NpgsqlConnection(_connectionString);
                        var profileStd = await sconn.ExecuteScalarAsync<string?>(
                            "SELECT standard FROM wj_students WHERE studentid = @s LIMIT 1", new { s = studentId });
                        if (!string.IsNullOrWhiteSpace(profileStd)) model.Standard = profileStd.Trim();
                    }
                    catch { /* keep the standard saved on the certificate */ }

                    using (var conn = new NpgsqlConnection(_connectionString))
                    {
                        await conn.OpenAsync();
                        using (var cmd = new NpgsqlCommand("SELECT featuredimage FROM courses WHERE courseid = @CourseID LIMIT 1", conn))
                        {
                            cmd.Parameters.AddWithValue("@CourseID", courseId);
                            model.CourseImage = (await cmd.ExecuteScalarAsync())?.ToString();
                        }

                        using (var cmd = new NpgsqlCommand("SELECT photourl FROM users WHERE userid = @InstituteID LIMIT 1", conn))
                        {
                            cmd.Parameters.AddWithValue("@InstituteID", instituteID);
                            model.InstituteUrl = (await cmd.ExecuteScalarAsync())?.ToString();
                        }
                    }

                    model.CertificationTemplateUrl = "/images/certificates/value-certificate-template.jpg";

                    // Old pattern chosen on School → Upload Certificate: the uploaded design, when there is one.
                    if (await HemFoundation.Services.Certificates.CertificatePattern.GetAsync(_connectionString, courseId, instituteID)
                        == HemFoundation.Services.Certificates.CertificatePattern.Old)
                    {
                        DataTable certificateData = await GetInstituteCertificateAsync(studentId, courseId, instituteID);
                        if (certificateData.Rows.Count > 0 && certificateData.Rows[0]["certificate"] != DBNull.Value)
                        {
                            model.CertificationTemplateUrl = "data:image/png;base64," + Convert.ToBase64String((byte[])certificateData.Rows[0]["certificate"]);
                            return PartialView("~/Views/Learn/Shared/_GetStudentCertificateViewOld.cshtml", model);
                        }
                    }
                    return PartialView("~/Views/Learn/Shared/_GetStudentCertificateViewNew.cshtml", model);
                }
                else
                {
                    string studentStandard = "";
                    int status = 0;
                    bool isEligible = true;

                    using (var conn = new NpgsqlConnection(_connectionString))
                    {
                        await conn.OpenAsync();
                        using (var cmd = new NpgsqlCommand("SELECT standard FROM wj_students WHERE studentid = @StudentID", conn))
                        {
                            cmd.Parameters.AddWithValue("@StudentID", studentId);
                            studentStandard = (await cmd.ExecuteScalarAsync())?.ToString() ?? "";
                        }
                    }

                    if (studentStandard.Contains("13") || studentStandard.Contains("14") || studentStandard.Contains("15"))
                    {
                        using (var conn = new NpgsqlConnection(_connectionString))
                        {
                            await conn.OpenAsync();
                            using (var cmd = new NpgsqlCommand("CALL public.hf_sp_gethigherstandardcompletion(@p_students_id, @p_status)", conn))
                            {
                                cmd.CommandType = CommandType.Text;
                                cmd.Parameters.AddWithValue("@p_students_id", studentId);

                                var statusParam = new NpgsqlParameter("@p_status", NpgsqlTypes.NpgsqlDbType.Integer)
                                {
                                    Direction = ParameterDirection.Output
                                };
                                cmd.Parameters.Add(statusParam);

                                await cmd.ExecuteNonQueryAsync();
                                status = statusParam.Value != DBNull.Value ? Convert.ToInt32(statusParam.Value) : 0;
                            }
                        }

                        if (status != 1)
                        {
                            isEligible = false;
                        }
                    }

                    if (!isEligible) return PartialView("_NotEligibleMessage");
                }
            }
            catch (Exception ex)
            {
                throw new Exception(ex.Message);
            }

            ViewBag.Courseid = courseId;
            ViewBag.StudentsID = studentId;
            ViewBag.Quizid = Quizid;
            ViewBag.isStudentCertification = true;
            return PartialView("_AffirmationView");
        }

        // Value image / school logo for the student's value certificate.
        // Served from this site so the page can draw it on a canvas and save it as PNG
        // (images from another domain would block the download).
        [HttpGet]
        public async Task<IActionResult> CertificateAsset(int courseId, string kind, int certId = 0)
        {
            int sessionUser = HttpContext.Session.GetInt32("UserID") ?? 0;
            bool loggedIn = sessionUser > 0 || !string.IsNullOrEmpty(HttpContext.Session.GetString("AdminId"));
            if (!loggedIn || (courseId <= 0 && certId <= 0)) return NotFound();
            bool wantLogo = string.Equals(kind, "logo", StringComparison.OrdinalIgnoreCase);

            var candidates = new List<string>();
            try
            {
                using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                // certId: a school/admin viewing a student's certificate; otherwise the student's own
                var row = certId > 0
                    ? await conn.QueryFirstOrDefaultAsync(
                        "SELECT userid, coalesce(courseid, 0)::int AS courseid, coalesce(instituteid, 0)::int AS instituteid, coalesce(standard, '')::text AS standard FROM wj_value_certification WHERE id = @id LIMIT 1",
                        new { id = certId })
                    : await conn.QueryFirstOrDefaultAsync(
                        "SELECT userid, coalesce(courseid, 0)::int AS courseid, coalesce(instituteid, 0)::int AS instituteid, coalesce(standard, '')::text AS standard FROM wj_value_certification WHERE userid = @u AND courseid = @c LIMIT 1",
                        new { u = sessionUser, c = courseId });
                if (row == null) return NotFound(); // only for an earned certificate

                int studentId = (int)row.userid;
                courseId = (int)row.courseid;

                if (wantLogo)
                {
                    // The student's school (primary association), else the school saved on the certificate.
                    int instituteId = await TryAsync(() => conn.ExecuteScalarAsync<int?>(@"
                        SELECT instituteid FROM wj_studentassociates WHERE studentid = @s AND instituteid IS NOT NULL
                        ORDER BY (isprimaryassociate::text IN ('1', 'true')) DESC LIMIT 1", new { s = studentId })) ?? 0;
                    if (instituteId <= 0) instituteId = (int)row.instituteid;
                    if (instituteId > 0)
                    {
                        var logo = await TryAsync(() => conn.ExecuteScalarAsync<string?>(
                            "SELECT photourl FROM users WHERE userid = @i LIMIT 1", new { i = instituteId }));
                        if (!string.IsNullOrWhiteSpace(logo) && !logo.Contains("default-avatar", StringComparison.OrdinalIgnoreCase))
                            candidates.Add(logo.Trim());
                    }
                }
                else
                {
                    // Standard from the student's profile, else the one saved on the certificate.
                    var standard = (await TryAsync(() => conn.ExecuteScalarAsync<string?>(
                        "SELECT standard FROM wj_students WHERE studentid = @s LIMIT 1", new { s = studentId })) ?? "").Trim();
                    if (standard.Length == 0) standard = ((string)row.standard).Trim();

                    var syl = await TryAsync(() => conn.QueryFirstOrDefaultAsync(
                        "SELECT coalesce(maincourseid, 0)::int AS maincourseid, coalesce(maincoursename, '')::text AS maincoursename FROM view_wj_syllabus WHERE courseid = @c LIMIT 1",
                        new { c = courseId }));
                    int mainCourseId = syl == null ? 0 : (int)syl.maincourseid;
                    string mainCourseName = syl == null ? "" : ((string)syl.maincoursename).Trim();

                    // Same images as the school's Value of the Year page (vw_valueitemmasters):
                    // this value in the student's standard first, then the value in any standard.
                    var values = await TryAsync(() => conn.QueryAsync<(string? Grade, string? Title, string? Url, int MainCourseId)>(@"
                        SELECT grade::text, valuetitleeng::text, valueimageurl::text, coalesce(maincourseid, 0)::int
                        FROM vw_valueitemmasters
                        WHERE (@m > 0 AND maincourseid = @m) OR lower(btrim(valuetitleeng)) = lower(@n)",
                        new { m = mainCourseId, n = mainCourseName }));
                    var list = (values ?? Enumerable.Empty<(string? Grade, string? Title, string? Url, int MainCourseId)>()).ToList();
                    bool SameGrade(string? g) => string.Equals((g ?? "").Trim(), standard, StringComparison.OrdinalIgnoreCase);
                    var ordered = list
                        .OrderByDescending(v => SameGrade(v.Grade) && mainCourseId > 0 && v.MainCourseId == mainCourseId)
                        .ThenByDescending(v => SameGrade(v.Grade))
                        .ThenByDescending(v => mainCourseId > 0 && v.MainCourseId == mainCourseId)
                        .ToList();
                    foreach (var v in ordered)
                    {
                        if (!string.IsNullOrWhiteSpace(v.Url)) candidates.Add(v.Url.Trim());
                        // the Value of the Year page shows this image when the value has none
                        if (!string.IsNullOrWhiteSpace(v.Title)) candidates.Add("https://www.hemvirtues.in/Uploads/Common_Document/" + v.Title.Trim() + ".jpg");
                    }
                    if (mainCourseName.Length > 0) candidates.Add("https://www.hemvirtues.in/Uploads/Common_Document/" + mainCourseName + ".jpg");
                    var featured = await TryAsync(() => conn.ExecuteScalarAsync<string?>(
                        "SELECT featuredimage FROM courses WHERE courseid = @c LIMIT 1", new { c = courseId }));
                    if (!string.IsNullOrWhiteSpace(featured)) candidates.Add(featured.Trim());
                }
            }
            catch (Exception ex)
            {
                HttpContext.RequestServices.GetService<ILogger<LearnController>>()?.LogWarning(ex, "CertificateAsset lookup failed");
                return NotFound();
            }

            foreach (var url in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var img = await LoadCertificateImageAsync(url);
                if (img != null)
                {
                    Response.Headers["Cache-Control"] = "private, max-age=3600";
                    return File(img.Value.Bytes, img.Value.ContentType);
                }
            }
            return NotFound();
        }

        private async Task<T?> TryAsync<T>(Func<Task<T>> f)
        {
            try { return await f(); }
            catch (Exception ex)
            {
                HttpContext.RequestServices.GetService<ILogger<LearnController>>()?.LogWarning(ex, "CertificateAsset query failed");
                return default;
            }
        }

        // Reads an image from wwwroot, or from our file server / site (hemvirtues hosts only).
        private async Task<(byte[] Bytes, string ContentType)?> LoadCertificateImageAsync(string url)
        {
            try
            {
                string path = url.Replace('\\', '/').Trim();
                var baseUrl = (_configuration["FileSettings:BaseUrl"] ?? "https://www.hemvirtues.in").TrimEnd('/');
                var hosts = new List<string>();
                if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    if (!Uri.TryCreate(path, UriKind.Absolute, out var uri)) return null;
                    var host = uri.Host.ToLowerInvariant();
                    var baseHost = Uri.TryCreate(baseUrl, UriKind.Absolute, out var bu) ? bu.Host.ToLowerInvariant() : "";
                    bool ours = host == baseHost || host.EndsWith("hemvirtues.in") || host.EndsWith("hemvirtues.com") || host == Request.Host.Host.ToLowerInvariant();
                    if (!ours) return null;
                    path = uri.AbsolutePath;
                    hosts.Add(uri.GetLeftPart(UriPartial.Authority));
                }
                else
                {
                    int k = path.IndexOf("/Uploads/", StringComparison.OrdinalIgnoreCase);
                    if (k > 0) path = path.Substring(k); // network-share paths
                    if (!path.StartsWith('/')) path = "/" + path;
                }
                var plainPath = Uri.UnescapeDataString(path);
                if (plainPath.Contains("..")) return null;

                // 1. a file of this site (profile photos are saved in wwwroot/uploads/...)
                var env = HttpContext.RequestServices.GetService<Microsoft.AspNetCore.Hosting.IWebHostEnvironment>();
                if (env?.WebRootPath != null)
                {
                    var local = Path.Combine(env.WebRootPath, plainPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                    if (System.IO.File.Exists(local))
                    {
                        var bytes = await System.IO.File.ReadAllBytesAsync(local);
                        var ct = ImageType(bytes);
                        if (ct != null) return (bytes, ct);
                    }
                }

                // 2. the file server
                try
                {
                    var dl = await _fileStorage.DownloadAsync(plainPath);
                    var type = dl == null ? null : ImageType(dl.FileBytes);
                    if (type != null) return (dl!.FileBytes, type);
                }
                catch { /* try a plain download below */ }

                // 3. a plain download, as the browser does on the Value of the Year page
                hosts.Add(baseUrl);
                hosts.Add("https://www.hemvirtues.in");
                var http = HttpContext.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient();
                http.Timeout = TimeSpan.FromSeconds(15);
                foreach (var h in hosts.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        var bytes = await http.GetByteArrayAsync(h.TrimEnd('/') + "/" + string.Join("/", plainPath.TrimStart('/').Split('/').Select(Uri.EscapeDataString)));
                        var ct = ImageType(bytes);
                        if (ct != null) return (bytes, ct);
                    }
                    catch { /* next host */ }
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static string? ImageType(byte[] b)
        {
            if (b.Length < 12) return null;
            if (b[0] == 0xFF && b[1] == 0xD8) return "image/jpeg";
            if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "image/png";
            if (b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46) return "image/gif";
            if (b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46 && b[8] == 0x57 && b[9] == 0x45) return "image/webp";
            return null;
        }

        private async Task<DataTable> GetInstituteCertificateAsync(int studentID, int courseID, int instituteID)
        {
            DataTable dt = new DataTable();
            using (var conn = new NpgsqlConnection(_connectionString))
            {
                await conn.OpenAsync();
                string functionCall = "";

                if (instituteID == 0)
                {
                    functionCall = "SELECT * FROM public.getcertificatedetails1(@p_studentID, @p_courseID, NULL)";
                }
                else
                {
                    bool hasCert = false;
                    using (var checkCmd = new NpgsqlCommand("SELECT 1 FROM wj_main_certificates WHERE instituteid = @InstituteID LIMIT 1", conn))
                    {
                        checkCmd.Parameters.AddWithValue("@InstituteID", instituteID);
                        hasCert = (await checkCmd.ExecuteScalarAsync() != null);
                    }

                    if (hasCert)
                    {
                        functionCall = "SELECT * FROM public.getcertificatedetails(@p_studentID, @p_courseID, @p_instituteID)";
                    }
                    else
                    {
                        functionCall = "SELECT * FROM public.getcertificatedetails1(@p_studentID, @p_courseID, NULL)";
                    }
                }

                using (var cmd = new NpgsqlCommand(functionCall, conn))
                {
                    cmd.Parameters.AddWithValue("@p_studentID", studentID);
                    cmd.Parameters.AddWithValue("@p_courseID", courseID);
                    if (instituteID != 0 && functionCall.Contains("@p_instituteID"))
                    {
                        cmd.Parameters.AddWithValue("@p_instituteID", instituteID);
                    }

                    using (var reader = await cmd.ExecuteReaderAsync())
                    {
                        dt.Load(reader);
                    }
                }
            }
            return dt;
        }
        [HttpPost]
        public async Task<IActionResult> UpdateStudentCertification(bool isStudentCertification, int studentId, int courseId, int quizId)
        {
            if (isStudentCertification)
            {
                bool result = await InsertStudentCertificateAsync(isStudentCertification, studentId, courseId, quizId);
                if (result)
                {
                    return Json(true);
                }
            }
            return Json(false);
        }

        public async Task<bool> InsertStudentCertificateAsync(bool isStudentCertification, int studentId, int courseId, int quizId)
        {
            try
            {
                string firstName = "";
                string lastName = "";
                string standard = "";
                string division = "";
                string emailId = "";
                string levelPath = "";
                int points = 0;
                long rank = 0;
                int? instituteId = null;
                string instituteName = "";
                string courseName = "";

                using (var conn = new NpgsqlConnection(_connectionString))
                {
                    await conn.OpenAsync();

                    // Use a transaction to ensure atomicity for reads/write
                    using (var transaction = await conn.BeginTransactionAsync())
                    {
                        try
                        {
                            // 1. Get Student Details from View
                            using (var cmd = new NpgsqlCommand("SELECT firstname, lastname, standard, division, emailid, levelpath, coins, rank FROM view_wj_students_details_info WHERE studentid = @StudentID LIMIT 1", conn, transaction))
                            {
                                cmd.CommandTimeout = 30; // Prevent hanging queries
                                cmd.Parameters.AddWithValue("@StudentID", studentId);
                                using (var reader = await cmd.ExecuteReaderAsync())
                                {
                                    if (await reader.ReadAsync())
                                    {
                                        firstName = reader["firstname"]?.ToString() ?? "";
                                        lastName = reader["lastname"]?.ToString() ?? "";
                                        standard = reader["standard"]?.ToString() ?? "";
                                        division = reader["division"]?.ToString() ?? "";
                                        emailId = reader["emailid"]?.ToString() ?? "";
                                        levelPath = reader["levelpath"]?.ToString() ?? "";
                                        points = reader["coins"] != DBNull.Value ? Convert.ToInt32(reader["coins"]) : 0;
                                        rank = reader["rank"] != DBNull.Value ? Convert.ToInt64(reader["rank"]) : 0;
                                    }
                                }
                            }

                            // 2. Get School Institute Association
                            using (var cmd = new NpgsqlCommand(@"
                        SELECT i.instituteid, i.""Name"" 
                        FROM wj_studentassociates a 
                        JOIN wj_institutes i ON a.instituteid = i.instituteid 
                        WHERE a.studentid = @StudentID AND i.institutetype = 'School' 
                        ORDER BY a.studentid DESC LIMIT 1", conn, transaction))
                            {
                                cmd.Parameters.AddWithValue("@StudentID", studentId);
                                using (var reader = await cmd.ExecuteReaderAsync())
                                {
                                    if (await reader.ReadAsync())
                                    {
                                        instituteId = reader["instituteid"] != DBNull.Value ? Convert.ToInt32(reader["instituteid"]) : (int?)null;
                                        instituteName = reader["name"]?.ToString() ?? "";
                                    }
                                }
                            }

                            // 3. Get Course Details
                            using (var cmd = new NpgsqlCommand("SELECT coursename FROM \"View_WJ_Courses\" WHERE courseid = @CourseID LIMIT 1", conn, transaction))
                            {
                                cmd.Parameters.AddWithValue("@CourseID", courseId);
                                var res = await cmd.ExecuteScalarAsync();
                                courseName = res?.ToString() ?? "";
                            }

                            // 4. Check if certification already exists
                            bool isExists = false;
                            using (var cmd = new NpgsqlCommand("SELECT 1 FROM wj_value_certification WHERE userid = @UserID AND isadminstatus::integer = 0 AND courseid = @CourseID LIMIT 1", conn, transaction))
                            {
                                cmd.Parameters.AddWithValue("@UserID", studentId);
                                cmd.Parameters.AddWithValue("@CourseID", courseId);
                                var res = await cmd.ExecuteScalarAsync();
                                isExists = (res != null);
                            }

                            // 5. Insert if it doesn't already exist
                            // 5. Insert if it doesn't already exist (removed 'rank' if it's missing from the table schema)
                            // 5. Insert if it doesn't already exist
                            if (!isExists)
                            {
                                using (var cmd = new NpgsqlCommand(@"
        INSERT INTO wj_value_certification (
            userid, firstname, lastname, standard, division, emailid, 
            instituteid, institutename, lavel, points, quizid, courseid, 
            coursename, status, iscompleted, isactive, isadminstatus, createdon, createdby
        ) VALUES (
            @UserID, @FirstName, @LastName, @Standard, @Division, @EmailId, 
            @InstituteId, @InstituteName, @Lavel, @Points, @QuizId, @CourseId, 
            @CourseName, '0'::bit, '0'::bit, @IsActive::integer::bit, '1'::bit, CURRENT_TIMESTAMP, @CreatedBy
        )", conn, transaction))
                                {
                                    cmd.Parameters.AddWithValue("@UserID", studentId);
                                    cmd.Parameters.AddWithValue("@FirstName", firstName);
                                    cmd.Parameters.AddWithValue("@LastName", lastName);
                                    cmd.Parameters.AddWithValue("@Standard", standard);
                                    cmd.Parameters.AddWithValue("@Division", division);
                                    cmd.Parameters.AddWithValue("@EmailId", emailId);
                                    cmd.Parameters.AddWithValue("@InstituteId", (object)instituteId ?? DBNull.Value);
                                    cmd.Parameters.AddWithValue("@InstituteName", instituteName);
                                    cmd.Parameters.AddWithValue("@Lavel", levelPath);
                                    cmd.Parameters.AddWithValue("@Points", points);
                                    cmd.Parameters.AddWithValue("@QuizId", quizId);
                                    cmd.Parameters.AddWithValue("@CourseId", courseId);
                                    cmd.Parameters.AddWithValue("@CourseName", courseName);
                                    cmd.Parameters.AddWithValue("@IsActive", isStudentCertification);
                                    cmd.Parameters.AddWithValue("@CreatedBy", studentId);

                                    await cmd.ExecuteNonQueryAsync();
                                }
                            }

                            await transaction.CommitAsync();
                        }
                        catch
                        {
                            await transaction.RollbackAsync();
                            throw;
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                // Helpful debugging hook: check console or log ex.Message if a timeout occurs
                Console.WriteLine($"Error inserting student certificate: {ex.Message}");
                return false;
            }
        }
        [HttpGet]
        public IActionResult DisplayScoreCard(int? id)
        {
            StudentProfileModel obj = new StudentProfileModel();
            try
            {
                // Retrieve UserID from session (ASP.NET Core Session syntax)
                int userID = HttpContext.Session.GetInt32("UserID") ?? 0;

                // Fallback or handle session structure based on your architecture
                int studentID = userID;

               

               // int coinCount = mng.GetStudentCoinCount(studentUSID);
                ViewBag.CoinCount = 0;
                

                if (id.HasValue && id.Value >= 1)
                {
                    studentID = id.Value;
                }

                if (userID == 0)
                {
                    return RedirectToAction("Index", "Learn", new { ID = id });
                }
                obj.StudentID = studentID;
                if (studentID >= 1)
                {
                    obj = GetStudentDetailsByID(studentID);

                    if (obj != null)
                    {
                        if (obj.StudentID >= 1)
                        {
                            obj.StudentID = obj.StudentID;
                        }
                        else
                        {
                            return RedirectToAction("Index", "Home");
                        }
                    }
                    else
                    {
                        return RedirectToAction("Index", "Home");
                    }
                }
                else
                {
                    return RedirectToAction("Index", "Home");
                }

                
            }
            catch (Exception ex)
            {
                // ASP.NET Core Exception Logging equivalent
               // _logger.LogError(ex, "Error occurred in DisplayScoreCard for ID: {Id}", id);
                TempData["ErrorMessage"] = "Error 404. Page Not Found.";
                return RedirectToAction("Index", "Home");
            }

            return View(obj);
        }
        public StudentProfileModel GetStudentDetailsByID(int studentID)
        {
            StudentProfileModel obj = new StudentProfileModel();
            int userID = HttpContext.Session.GetInt32("UserID") ?? 0;

            try
            {
                obj.IsMobileVerified = false;
                obj.IsEmailVerified = false;
                obj.IsProfileUpdated = false;
                int profileupdatecount = 0;

                // 1. Fetch student base details directly from your Users/Students table using EF Core
                var student = _context.ViewWjStudentsDetailsInfo.Where(u => u.StudentId == studentID).FirstOrDefault();
                // Note: Change `_context.Users` to whatever your actual table/DbSet is named (e.g., _context.Students)

                if (student != null)
                {
                    obj.StudentID = student.StudentId;
                    obj.FirstName = student.FirstName;
                    obj.LastName = student.LastName;
                    obj.EmailID = student.EmailId;
                    obj.MobileNo = student.MobileNo;
                    //obj.DOB = student.DOB;
                    obj.AddressLine1 = student.AddressLine1;
                    obj.CityName = student.CityName;
                    obj.Gender = student.Gender;
                    obj.Pincode = student.Pincode;
                    //obj.GardianName = student.GuardianName; // Check property spelling (Gardian vs Guardian)
                    obj.InstituteID = student.InstituteID ?? 0;
                    obj.InstituteName = student.InstituteName;
                    obj.IsMobileVerified = student.IsMobileVerified;
                    obj.IsEmailVerified = student.IsEmailVerified;
                }

               
                obj.Coins = 0;

                if (obj.InstituteID != null && obj.InstituteID > 0)
                {
                    // Already set above from student entity
                }
                else
                {
                    profileupdatecount++;
                    obj.IsProfileUpdated = true;
                }

                if (string.IsNullOrEmpty(obj.GardianName))
                {
                    obj.IsProfileUpdated = true;
                    profileupdatecount++;
                }

                if (string.IsNullOrEmpty(obj.FirstName) || string.IsNullOrEmpty(obj.LastName) ||
                    string.IsNullOrEmpty(obj.EmailID) || string.IsNullOrEmpty(obj.MobileNo) ||
                    !obj.DOB.HasValue || string.IsNullOrEmpty(obj.AddressLine1) ||
                    string.IsNullOrEmpty(obj.CityName) || string.IsNullOrEmpty(obj.Gender) ||
                    string.IsNullOrEmpty(obj.Pincode))
                {
                    obj.IsProfileUpdated = true;
                }

                if (!obj.IsMobileVerified.GetValueOrDefault(false))
                {
                    profileupdatecount++;
                }
                else if (!obj.IsEmailVerified.GetValueOrDefault(false))
                {
                    profileupdatecount++;
                }

                // 3. Get Referral Code
                var referralcode = _context.WJ_ReferralCodes
                                           .Where(x => x.UserID == studentID)
                                           .Select(x => x.ReferralCode)
                                           .FirstOrDefault();
                obj.ReferralCode = referralcode;
                obj.IsPaid = true;

                if (userID == studentID)
                {
                    obj.IsMyPage = true;
                }

                obj.IsDailySpin = false;
            }
            catch (Exception ex)
            {
                string msg = "Error 404. Page not Found.";
                throw new Exception(msg, ex);
            }
            return obj;
        }
        [HttpGet]        
        public IActionResult GetStudent_SummaryReportPartial1(int studentID, int instituteID)
        {
            TempData["ID"] = studentID;
            TempData["StudentID"] = studentID;
            ViewBag.StudentID = studentID;
            TempData["InsID"] = instituteID.ToString();
            ViewBag.InstituteID = instituteID;

            StundetSummaryReportModel stundetSummaryReportModel = new StundetSummaryReportModel
            {
                StudentID = studentID,
                InstituteID = instituteID,
                StudentDetailList = new List<StudentDetailSummary>()
            };

            try
            {
                string connectionString = _connectionString;
                using (var connection = new Npgsql.NpgsqlConnection(connectionString))
                {
                    connection.Open();

                    // Transactions are mandatory when fetching refcursors in PostgreSQL
                    using (var transaction = connection.BeginTransaction())
                    {
                        using (var command = new Npgsql.NpgsqlCommand("SELECT * FROM \"Sp_Studnet_ReportSummary\"(@p1, @p2, @p3, @p4, @p5)", connection))
                        {
                            command.Parameters.AddWithValue("p1", studentID);
                            command.Parameters.AddWithValue("p2", instituteID);
                            command.Parameters.AddWithValue("p3", DBNull.Value); // MainCourseID
                            command.Parameters.AddWithValue("p4", "Display");     // Action
                            command.Parameters.AddWithValue("p5", DBNull.Value); // CourseID

                            // Declare output refcursors for PostgreSQL function
                            command.Parameters.Add(new Npgsql.NpgsqlParameter("ref1", NpgsqlTypes.NpgsqlDbType.Refcursor) { Direction = ParameterDirection.Output });
                            command.Parameters.Add(new Npgsql.NpgsqlParameter("ref2", NpgsqlTypes.NpgsqlDbType.Refcursor) { Direction = ParameterDirection.Output });
                            command.Parameters.Add(new Npgsql.NpgsqlParameter("ref3", NpgsqlTypes.NpgsqlDbType.Refcursor) { Direction = ParameterDirection.Output });

                            using (var reader = command.ExecuteReader())
                            {
                                // Because refcursors return cursor names as strings first, we fetch from those cursors 
                                // Or if mapped cleanly via Dapper, you can fetch multi-query datasets easily.
                            }
                        }
                        transaction.Commit();
                    }
                }

                HttpContext.Session.SetInt32("StudentID", studentID);
                HttpContext.Session.SetInt32("InstituteID", instituteID);

                if (User.IsInRole("WJ_Students"))
                {
                    return PartialView("~/Views/Learn/Shared/StudentSummary_Report.cshtml", stundetSummaryReportModel);
                }
                else
                {
                    return PartialView("~/Views/Learn/Shared/Teacher_Student_Summary_Report.cshtml", stundetSummaryReportModel);
                }
            }
            catch (Exception ex)
            {
               // _logger.LogError(ex, "Error in GetStudent_SummaryReportPartial for StudentID: {StudentId}", studentID);

                if (User.IsInRole("WJ_Students"))
                {
                    return PartialView("~/Views/Learn/Shared/StudentSummary_Report.cshtml", null);
                }
                else
                {
                    return PartialView("~/Views/Learn/Shared/Teacher_Student_Summary_Report.cshtml", null);
                }
            }
        }
        public IActionResult GetStudent_SummaryReportPartial(int studentID, int instituteID)
        {
            TempData["ID"] = studentID;
            TempData["StudentID"] = studentID;
            ViewBag.StudentID = studentID;
            TempData["InsID"] = instituteID.ToString();
            ViewBag.InstituteID = instituteID;
            String roleNAME = HttpContext.Session.GetString("UserRole") ?? "NA";
            StundetSummaryReportModel stundetSummaryReportModel = new StundetSummaryReportModel
            {
                StudentID = studentID,
                InstituteID = instituteID,
                StudentDetailList = new List<StudentDetailSummary>()
            };

            try
            {
                string connectionString = _connectionString;
                using (var connection = new Npgsql.NpgsqlConnection(connectionString))
                {
                    connection.Open();

                    // Transactions are mandatory when fetching refcursors in PostgreSQL
                    using (var transaction = connection.BeginTransaction())
                    {
                        // 1. First, call the function which returns the cursor names
                        string ref1Name = string.Empty;
                        string ref2Name = string.Empty;
                        string ref3Name = string.Empty;

                        using (var command = new Npgsql.NpgsqlCommand("SELECT * FROM \"Sp_Studnet_ReportSummary\"(@p1, @p2, @p3, @p4, @p5)", connection))
                        {
                            command.Transaction = transaction;
                            command.Parameters.AddWithValue("p1", studentID);
                            command.Parameters.AddWithValue("p2", instituteID);
                            command.Parameters.AddWithValue("p3", DBNull.Value); // MainCourseID
                            command.Parameters.AddWithValue("p4", "Display");     // Action
                            command.Parameters.AddWithValue("p5", DBNull.Value); // CourseID

                            // Declare output refcursors for PostgreSQL function
                            command.Parameters.Add(new Npgsql.NpgsqlParameter("ref1", NpgsqlTypes.NpgsqlDbType.Refcursor) { Direction = ParameterDirection.Output });
                            command.Parameters.Add(new Npgsql.NpgsqlParameter("ref2", NpgsqlTypes.NpgsqlDbType.Refcursor) { Direction = ParameterDirection.Output });
                            command.Parameters.Add(new Npgsql.NpgsqlParameter("ref3", NpgsqlTypes.NpgsqlDbType.Refcursor) { Direction = ParameterDirection.Output });

                            using (var reader = command.ExecuteReader())
                            {
                                if (reader.Read())
                                {
                                    ref1Name = reader.GetString(0);
                                    ref2Name = reader.GetString(1);
                                    ref3Name = reader.GetString(2);
                                }
                            }
                        }

                        // Helper local function to fetch data from individual cursors using independent commands within the same transaction
                        DataTable FetchCursorData(string cursorName)
                        {
                            var dt = new DataTable();
                            using (var fetchCmd = new Npgsql.NpgsqlCommand($"FETCH ALL FROM \"{cursorName}\"", connection))
                            {
                                fetchCmd.Transaction = transaction;
                                using (var fetchReader = fetchCmd.ExecuteReader())
                                {
                                    dt.Load(fetchReader);
                                }
                            }
                            return dt;
                        }

                        // 2. Fetch the 3 corresponding tables matching the legacy DataSets
                        DataTable dtStudentInfo = FetchCursorData(ref1Name);
                        DataTable dtMcqPracticalCount = FetchCursorData(ref2Name);
                        DataTable dtDropdownCourses = FetchCursorData(ref3Name);

                        // Populate Dropdown for Views
                        var courseList = dtDropdownCourses.AsEnumerable().Select(row => new {
                            MainCourseID = row["MainCourseID"],
                            MainCourseName = row["MainCourseName"]
                        }).ToList();

                        ViewBag.listCourse = new Microsoft.AspNetCore.Mvc.Rendering.SelectList(
                            courseList,
                            "MainCourseID",
                            "MainCourseName"
                        );
                        // 3. Map Student Information (Table 0 / ref1)
                        if (dtStudentInfo.Rows.Count > 0)
                        {
                            DataRow row = dtStudentInfo.Rows[0];
                            stundetSummaryReportModel.StudentName = Convert.ToString(row["StudentName"]);

                            string div = Convert.ToString(row["Division"]);
                            stundetSummaryReportModel.Division = string.IsNullOrEmpty(div) ? "--" : div;

                            stundetSummaryReportModel.Stanadard = Convert.ToString(row["Standard"]);

                            string schName = Convert.ToString(row["SchoolName"]);
                            stundetSummaryReportModel.SchoolName = string.IsNullOrEmpty(schName) ? "--" : schName;
                        }

                        // 4. Map Counts (Table 1 / ref2) - Optional handling matching legacy structure if needed
                        if (dtMcqPracticalCount.Rows.Count > 0)
                        {
                            // Loop or assign depending on your model properties for MCQ / Practical counts
                            foreach (DataRow r in dtMcqPracticalCount.Rows)
                            {
                                string courseName = Convert.ToString(r["CourseName"]);
                                int fearlessCount = Convert.ToInt32(r["Fearless"]);
                                if (courseName == "MCQ")
                                {
                                    stundetSummaryReportModel.ToTalMCQ = fearlessCount < 0 ? 0 : fearlessCount;
                                }
                                else if (courseName == "Practical")
                                {
                                    stundetSummaryReportModel.TotalPractical = fearlessCount < 0 ? 0 : fearlessCount;
                                }
                            }
                            stundetSummaryReportModel.GrandTotalMCQPractical = stundetSummaryReportModel.ToTalMCQ + stundetSummaryReportModel.TotalPractical;
                        }

                        transaction.Commit();
                    }
                }

                HttpContext.Session.SetInt32("StudentID", studentID);
                HttpContext.Session.SetInt32("InstituteID", instituteID);

                if (roleNAME=="WJ_Students")
                {
                    return PartialView("~/Views/Learn/Shared/StudentSummary_Report.cshtml", stundetSummaryReportModel);
                }
                else
                {
                    return PartialView("~/Views/Learn/Shared/Teacher_Student_Summary_Report.cshtml", stundetSummaryReportModel);
                }
            }
            catch (Exception ex)
            {
                // _logger.LogError(ex, "Error in GetStudent_SummaryReportPartial for StudentID: {StudentId}", studentID);

                if (roleNAME == "WJ_Students")
                {
                    return PartialView("~/Views/Learn/Shared/StudentSummary_Report.cshtml", null);
                }
                else
                {
                    return PartialView("~/Views/Learn/Shared/Teacher_Student_Summary_Report.cshtml", null);
                }
            }
        }

        public JsonResult GetCoursesList(string CourseID, string StudentID, int InstituteID)
        {
            int studentID = Convert.ToInt32(StudentID);
            if (TempData != null)
            {
                if (TempData["ID"] != null)
                {
                    StudentID = TempData["ID"].ToString();
                    studentID = Convert.ToInt32(StudentID);
                }
                if (TempData["InsID"] != null)
                {
                    InstituteID = Convert.ToInt32(TempData["InsID"]);
                }
            }
            int courseId = Convert.ToInt32(CourseID);

            DataTable dtDetails = new DataTable();
            string cursorName = string.Empty;

            try
            {
                string connectionString = _connectionString;
                using (var connection = new Npgsql.NpgsqlConnection(connectionString))
                {
                    connection.Open();
                    using (var transaction = connection.BeginTransaction())
                    {
                        // 1. Call function and retrieve the returned cursor name using ExecuteScalar
                        using (var command = new Npgsql.NpgsqlCommand("SELECT \"SP_Studnet_ReportSummarydemo_updated2026\"(@p1, @p2, @p3, @p4, @p5)", connection))
                        {
                            command.Transaction = transaction;
                            command.Parameters.AddWithValue("p1", studentID);
                            command.Parameters.AddWithValue("p2", InstituteID);
                            command.Parameters.AddWithValue("p3", courseId);
                            command.Parameters.AddWithValue("p4", "DisplayDetials");
                            command.Parameters.AddWithValue("p5", DBNull.Value); // CourseID

                            cursorName = command.ExecuteScalar()?.ToString();
                        }

                        // 2. Fetch the data out of the returned cursor within the same transaction
                        if (!string.IsNullOrEmpty(cursorName))
                        {
                            using (var fetchCmd = new Npgsql.NpgsqlCommand($"FETCH ALL FROM \"{cursorName}\"", connection))
                            {
                                fetchCmd.Transaction = transaction;
                                using (var fetchReader = fetchCmd.ExecuteReader())
                                {
                                    dtDetails.Load(fetchReader);
                                }
                            }
                        }

                        transaction.Commit();
                    }
                }
            }
            catch (Exception ex)
            {
                // Log exception if needed
            }

            string pblStatusElement = "";
            if (dtDetails.Rows.Count > 3)
            {
                if (dtDetails.Rows[3]["pblStatusElement"] != DBNull.Value)
                {
                    pblStatusElement = dtDetails.Rows[3]["pblStatusElement"].ToString();
                }
            }

            var listValues = DataTableToJSONWithStringBuilder(dtDetails);

            return Json(new { listValues = listValues, pblStatus = pblStatusElement });
        }
        public static string DataTableToJSONWithStringBuilder(DataTable table)
        {
            var JSONString = new StringBuilder();
            if (table.Rows.Count > 0)
            {
                JSONString.Append("[");
                for (int i = 0; i < table.Rows.Count; i++)
                {
                    JSONString.Append("{");
                    for (int j = 0; j < table.Columns.Count; j++)
                    {
                        if (j < table.Columns.Count - 1)
                        {
                            JSONString.Append("\"" + table.Columns[j].ColumnName.ToString() + "\":" + "\"" + table.Rows[i][j].ToString() + "\",");
                        }
                        else if (j == table.Columns.Count - 1)
                        {
                            JSONString.Append("\"" + table.Columns[j].ColumnName.ToString() + "\":" + "\"" + table.Rows[i][j].ToString() + "\"");
                        }
                    }
                    if (i == table.Rows.Count - 1)
                    {
                        JSONString.Append("}");
                    }
                    else
                    {
                        JSONString.Append("},");
                    }
                }
                JSONString.Append("]");
            }
            return JSONString.ToString();
        }
        [HttpGet]
        public IActionResult PrintStudentScorecard(int? id)
        {
            int targetStudentId = id ?? HttpContext.Session.GetInt32("UserID") ?? 0;
           // int instituteId = HttpContext.Session.GetInt32("InstituteID") ?? 1;

            if (targetStudentId == 0) return NotFound("The system cannot identify this student.");

            var model = new PrintableScorecardViewModel
            {
                AcademicYear = "2026-2027",
                AcademicScores = new List<AcademicScoreLine>(),
                ValueScores = new List<ValueCourseScoreLine>()
            };

            

            using (var conn = new Npgsql.NpgsqlConnection(_connectionString))
            {
                conn.Open();

                // 1. Fetch Core Profile Data Details (Fixed verbatim string quotes and multi-line syntax)
                string studentSql = @"
            SELECT s.studentid, 
                   COALESCE(s.firstname, '') || ' ' || COALESCE(s.lastname, '') AS ""FullName"", 
                   s.institutename AS ""InstituteName"", 
                   s.standard,
                   iu.photourl AS ""SchoolLogoUrl""
            FROM hf_view_studentsdetails s 
            LEFT JOIN users iu ON iu.userid = s.instituteid
            WHERE s.studentID = @StudentID";
                using (var cmd = new Npgsql.NpgsqlCommand(studentSql, conn))
                {
                    cmd.Parameters.AddWithValue("StudentID", targetStudentId);
                    using (var rdr = cmd.ExecuteReader())
                    {
                        if (rdr.Read())
                        {
                            model.StudentName = rdr["FullName"]?.ToString()?.Trim();
                            model.InstituteName = rdr["InstituteName"]?.ToString()?.Trim();
                            model.Standard = rdr["Standard"]?.ToString()?.Trim();
                            var logoVal = rdr["SchoolLogoUrl"] != DBNull.Value ? rdr["SchoolLogoUrl"]?.ToString()?.Trim() : null;
                            model.SchoolLogoUrl = (!string.IsNullOrWhiteSpace(logoVal) && logoVal != "-") ? logoVal : null;
                        }
                    }
                }

                // 2. Fetch Academic Records Matrix via PostgreSQL Function/Procedure
                using (var cmd = new Npgsql.NpgsqlCommand("SELECT * FROM \"HF_SP_GetStudentHolisticAcademicReport\"(@StudentID)", conn))
                {
                    cmd.Parameters.AddWithValue("StudentID", targetStudentId);
                    using (var rdr = cmd.ExecuteReader())
                    {
                        int passingMarksOrdinal = -1;
                        for (int i = 0; i < rdr.FieldCount; i++)
                        {
                            if (string.Equals(rdr.GetName(i), "PassingMarks", StringComparison.OrdinalIgnoreCase))
                            {
                                passingMarksOrdinal = i;
                                break;
                            }
                        }

                        while (rdr.Read())
                        {
                            bool isAbsent = rdr["IsAbsent"] != DBNull.Value && Convert.ToBoolean(rdr["IsAbsent"]);
                            decimal maxMarks = rdr["MaxMarks"] != DBNull.Value ? Convert.ToDecimal(rdr["MaxMarks"]) : 0m;
                            decimal marksObtained = isAbsent ? 0m : (rdr["MarksObtained"] != DBNull.Value ? Convert.ToDecimal(rdr["MarksObtained"]) : 0m);
                            decimal passingMarks = (passingMarksOrdinal >= 0 && !rdr.IsDBNull(passingMarksOrdinal))
                                ? Convert.ToDecimal(rdr.GetValue(passingMarksOrdinal))
                                : 0m;

                            model.AcademicScores.Add(new AcademicScoreLine
                            {
                                SubjectName = rdr["SubjectName"]?.ToString(),
                                TermName = rdr["TermName"]?.ToString(),
                                MaxMarks = maxMarks,
                                PassingMarks = passingMarks,
                                MarksObtained = marksObtained,
                                Status = rdr["Status"]?.ToString()
                            });
                        }
                    }
                }

                // 3. Fetch Value-Based Score Matrix Rows
                string valueSql = "SELECT * FROM \"SP_GetStudentActivityLogMarks\"(@StudentID, @Standard)";

                using (var cmd = new Npgsql.NpgsqlCommand(valueSql, conn))
                {
                    cmd.Parameters.AddWithValue("StudentID", targetStudentId);
                    cmd.Parameters.AddWithValue("Standard", model.Standard ?? (object)DBNull.Value);

                    using (var rdr = cmd.ExecuteReader())
                    {
                        while (rdr.Read())
                        {
                            int mcq = rdr["MCQ_MarksObtain"] != DBNull.Value ? Convert.ToInt32(rdr["MCQ_MarksObtain"]) : 0;
                            int practical = rdr["Practical_MarksObtain"] != DBNull.Value ? Convert.ToInt32(rdr["Practical_MarksObtain"]) : 0;
                            int pbl = rdr["PBL_MarksObtain"] != DBNull.Value ? Convert.ToInt32(rdr["PBL_MarksObtain"]) : 0;

                            model.ValueScores.Add(new ValueCourseScoreLine
                            {
                                CourseName = rdr["MainCourseName"]?.ToString() ?? "Unnamed Course",
                                McqMarks = mcq,
                                PracticalMarks = practical,
                                PblMarks = pbl,
                                GrandTotal = (mcq + practical + pbl)
                            });
                        }
                    }
                }
            }

            // Resolve safe previous page URL from returnUrl query or same-host Referer header
            string? returnUrl = Request.Query["returnUrl"].FirstOrDefault();
            string referer = Request.Headers["Referer"].ToString();
            string? previousUrl = null;

            if (!string.IsNullOrWhiteSpace(returnUrl)
                && Url.IsLocalUrl(returnUrl)
                && !returnUrl.Contains("PrintStudentScorecard", StringComparison.OrdinalIgnoreCase))
            {
                previousUrl = returnUrl;
            }
            else if (!string.IsNullOrWhiteSpace(referer)
                && Uri.TryCreate(referer, UriKind.Absolute, out var refUri)
                && string.Equals(refUri.Host, Request.Host.Host, StringComparison.OrdinalIgnoreCase)
                && !refUri.AbsolutePath.Contains("PrintStudentScorecard", StringComparison.OrdinalIgnoreCase)
                && Url.IsLocalUrl(refUri.PathAndQuery))
            {
                previousUrl = refUri.PathAndQuery;
            }

            ViewBag.PreviousURL = previousUrl;

            // Provide DefaultURL from session to the view (fallback to Dashboard index)
            var sessionUrl = HttpContext.Session.GetString("DefaultURL");
            ViewBag.DefaultURL = string.IsNullOrEmpty(sessionUrl) ? Url.Action("Index", "Home") : sessionUrl;

            return View(model);
        }

        [HttpPost]
        public IActionResult ExportStudentSummaryReport([FromBody] ReportRequestModel model)
        {
            int studentID = Convert.ToInt32(model.studentIDstr);
            int instituteID = Convert.ToInt32(model.instituteIDstr);
            
            try
            {
                string connString = _configuration.GetConnectionString("DefaultConnection");
                DataSet essr = new DataSet();
                DataTable pblReportDataTable = new DataTable("PBL Report");

                using (var conn = new Npgsql.NpgsqlConnection(connString))
                {
                    conn.Open();

                    // 1. Execute batched multi-result-set query for Student Details, MCQ, and Practical Marks
                    string summaryBatchSql = @"
                -- Table 0: Student Details
                SELECT 
                    wjs.studentid AS ""StudentID"",
                    u.firstname || ' ' || u.lastname AS ""StudentName"",
                    u.gender AS ""Gender"",
                    wjs.standard AS ""Standard"",
                    wjs.division AS ""Division"",
                    u.mobileno AS ""MobileNo"",
                    u.cityname AS ""CityName"",
                    wji.""Name"" AS ""SchoolName""
                FROM wj_students AS wjs
                LEFT JOIN users AS u ON u.userid = wjs.studentid
                LEFT JOIN wj_studentassociates AS wjsa ON wjsa.studentid = wjs.studentid
                LEFT JOIN wj_institutes AS wji ON wji.instituteid = wjsa.instituteid
                WHERE wjs.studentid = @StudentID;

                -- Table 1: MCQ Marks
                SELECT 
                    wjs.studentid AS ""StudentID"",                  
                    u.firstname || ' ' || u.lastname AS ""Student_Name"",                  
                    wjs.standard AS ""Standard"",                  
                    vs.maincoursename AS ""MainCourseName"",                  
                    c.coursename AS ""CourseName"",                  
                    t.topicname AS ""TopicName"",                 
                    '5' AS ""TotalMarks"",                
                    e.marksobtain AS ""MarksObtain"",                  
                    e.starttime AS ""Activity_Date""                  
                FROM hf_view_diffrentexaminationrecords AS e                   
                LEFT JOIN wj_students AS wjs ON e.userid = wjs.studentid                  
                LEFT JOIN users AS u ON u.userid = e.userid                  
                LEFT JOIN topics AS t ON t.topicid = e.examtopicid                  
                LEFT JOIN courses AS c ON c.courseid = t.courseid                  
                LEFT JOIN view_wj_syllabus AS vs ON vs.courseid = t.courseid                  
                WHERE e.endtime IS NOT NULL 
                  AND e.endtime::text <> '0'
                  AND c.courseallocatedto <> 'Teacher' 
                  AND c.coursename <> 'HEM-Sampark Mega Quiz' 
                  AND t.topicname <> 'Belief Survey MCQ' 
                  AND vs.maincoursename NOT LIKE '%Beliefs%' 
                  AND wjs.studentid = @StudentID  
                  AND wjs.studentid IS NOT NULL 
                  AND wjs.studentid <> 0;

                -- Table 2: Practical Marks
                SELECT DISTINCT 
                    wjs.studentid AS ""StudentID"",                  
                    u.firstname || ' ' || u.lastname AS ""Student_Name"",                  
                    wjs.standard AS ""Standard"",                  
                    COALESCE(vs.maincoursename, 'NA') AS ""MainCourseName"",                  
                    COALESCE(c.coursename, 'NA') AS ""CourseName"",                  
                    COALESCE(pa.title, 'NA') AS ""Title"",                 
                    COALESCE(pa.coins, 0) AS ""TotalMarks"",                
                    CASE      
                        WHEN pa.code = 'G_E_10' THEN '10'        
                        WHEN pa.title NOT IN ('Game','Ken Ken','Futoshiki','Puzzle','Scramble','Wordgame') THEN '5'           
                        WHEN pa.title = 'Game' THEN (SELECT COUNT(DISTINCT game24id) FROM game24solution WHERE game24solution.courseid = pa.courseid AND game24solution.iscreatedby = wjs.studentid AND game24solution.solutionanswers <> 'NA' AND game24solution.game24id <> 0)  
                        WHEN pa.title = 'Ken Ken' THEN (SELECT COUNT(DISTINCT kmid) FROM ken_answers WHERE ken_answers.courseid = pa.courseid AND ken_answers.iscreatedby = wjs.studentid AND ken_answers.kmid NOT IN ('345','346','350','351','352') And ken_answers.isanswer!=0)                   
                        WHEN pa.title = 'Futoshiki' THEN (SELECT COUNT(DISTINCT fid) FROM futoshiki_answer WHERE futoshiki_answer.courseid = pa.courseid AND futoshiki_answer.iscreatedby = wjs.studentid AND futoshiki_answer.fid <> 0 AND futoshiki_answer.isanswer!=0)   
                         WHEN pa.title = 'Puzzle' THEN (SELECT COUNT(DISTINCT pztranid)*2 FROM puzzletransaction WHERE puzzletransaction.courseid = pa.courseid AND puzzletransaction.isresolvedby = wjs.studentid AND puzzletransaction.isresolved ='Y')   
                         WHEN pa.title = 'Scramble' THEN (SELECT (COUNT(ansid) * 2) FROM wj_scrambleanswer WHERE userid = wjs.studentid AND answer IS NOT NULL AND questionid IN (SELECT id FROM wj_scramblequestion WHERE courseid = pa.courseid)) 
                        WHEN pa.title IN ('Wordgame') THEN '2'                  
                        ELSE '0' 
                    END AS ""MarksObtain"",                  
                    p.createddate::DATE AS ""Activity_Date""                  
                FROM hf_view_praticalsubmissionrecords AS p                  
                LEFT JOIN wj_students AS wjs ON p.studentid = wjs.studentid                  
                LEFT JOIN users AS u ON u.userid = p.studentid                  
                LEFT JOIN wj_practicals AS pa ON pa.practicalid = p.practicalid                  
                LEFT JOIN courses AS c ON c.courseid = pa.courseid                  
                LEFT JOIN view_wj_syllabus AS vs ON vs.courseid = c.courseid                  
                WHERE wjs.studentid = @StudentID 
                  AND pa.code NOT IN ('G_E_010','G_E_011');
            ";

                    using (var cmd = new Npgsql.NpgsqlCommand(summaryBatchSql, conn))
                    {
                        cmd.Parameters.AddWithValue("StudentID", studentID);
                        using (var reader = cmd.ExecuteReader())
                        {
                            // Read Result Set 1: Student Details
                            DataTable dtStudent = new DataTable("StudentDetails");
                            dtStudent.Load(reader);
                            essr.Tables.Add(dtStudent);

                            // Read Result Set 2: MCQ
                            DataTable dtMcq = new DataTable("MCQ");
                            dtMcq.Load(reader);
                            essr.Tables.Add(dtMcq);

                            // Read Result Set 3: Practical
                            DataTable dtPractical = new DataTable("Practical");
                            dtPractical.Load(reader);
                            essr.Tables.Add(dtPractical);
                        }
                    }

                    // 2. Execute PBL Report Function
                    string pblQuery = "SELECT * FROM \"PBL_Report_Student\"(@StudentID)";
                    using (var cmd = new Npgsql.NpgsqlCommand(pblQuery, conn))
                    {
                        cmd.Parameters.AddWithValue("StudentID", studentID);
                        using (var reader = cmd.ExecuteReader())
                        {
                            pblReportDataTable.Load(reader);
                        }
                    }
                }

                // Assign table names matching the original design
                if (essr.Tables.Count > 0) essr.Tables[0].TableName = "StudentDetails";
                if (essr.Tables.Count > 1) essr.Tables[1].TableName = "MCQ";
                if (essr.Tables.Count > 2) essr.Tables[2].TableName = "Practical";
                pblReportDataTable.TableName = "PBL Report";

                using (XLWorkbook wb = new XLWorkbook())
                {
                    if (essr.Tables.Count > 0) wb.Worksheets.Add(essr.Tables[0], "StudentDetails");
                    if (essr.Tables.Count > 1) wb.Worksheets.Add(essr.Tables[1], "MCQ");
                    if (essr.Tables.Count > 2) wb.Worksheets.Add(essr.Tables[2], "Practical");
                    wb.Worksheets.Add(pblReportDataTable, "PBL");

                    // Extract distinct MainCourseNames safely
                    var distinctMainCourses = new List<string>();
                    if (essr.Tables.Count > 1)
                        distinctMainCourses.AddRange(essr.Tables[1].AsEnumerable().Select(row => row["MainCourseName"].ToString()));
                    if (essr.Tables.Count > 2)
                        distinctMainCourses.AddRange(essr.Tables[2].AsEnumerable().Select(row => row["MainCourseName"].ToString()));
                    distinctMainCourses.AddRange(pblReportDataTable.AsEnumerable().Select(row => row["MainCourseName"].ToString()));
                    distinctMainCourses = distinctMainCourses.Distinct().ToList();

                    // Create separate sheets for each MainCourse
                    foreach (var mainCourse in distinctMainCourses)
                    {
                        var ws = wb.Worksheets.Add(mainCourse);
                        int currentRow = 1;

                        // Process MCQ Data
                        if (essr.Tables.Count > 1)
                        {
                            DataTable mcqTable = essr.Tables[1].Clone();
                            var mcqRows = essr.Tables[1].AsEnumerable().Where(row => row["MainCourseName"].ToString() == mainCourse);
                            foreach (var row in mcqRows) mcqTable.ImportRow(row);

                            if (mcqTable.Rows.Count > 0)
                            {
                                ws.Cell(currentRow, 1).Value = $"{mainCourse} - MCQ Data";
                                ws.Cell(currentRow, 1).Style.Font.Bold = true;
                                currentRow++;
                                ws.Cell(currentRow, 1).InsertTable(mcqTable);
                                currentRow += mcqTable.Rows.Count + 3;
                            }
                        }

                        // Process Practical Data
                        if (essr.Tables.Count > 2)
                        {
                            DataTable practicalTable = essr.Tables[2].Clone();
                            var practicalRows = essr.Tables[2].AsEnumerable().Where(row => row["MainCourseName"].ToString() == mainCourse);
                            foreach (var row in practicalRows) practicalTable.ImportRow(row);

                            if (practicalTable.Rows.Count > 0)
                            {
                                ws.Cell(currentRow, 1).Value = $"{mainCourse} - Practical Data";
                                ws.Cell(currentRow, 1).Style.Font.Bold = true;
                                currentRow++;
                                ws.Cell(currentRow, 1).InsertTable(practicalTable);
                                currentRow += practicalTable.Rows.Count + 3;
                            }
                        }

                        // Process PBL Data
                        DataTable pblTable = pblReportDataTable.Clone();
                        var pblRows = pblReportDataTable.AsEnumerable().Where(row => row["MainCourseName"].ToString() == mainCourse);
                        foreach (var row in pblRows) pblTable.ImportRow(row);

                        if (pblTable.Rows.Count > 0)
                        {
                            ws.Cell(currentRow, 1).Value = $"{mainCourse} - PBL Report";
                            ws.Cell(currentRow, 1).Style.Font.Bold = true;
                            currentRow++;
                            ws.Cell(currentRow, 1).InsertTable(pblTable);
                        }
                    }

                    // Create Summary Sheet
                    DataTable summaryTable = new DataTable();
                    summaryTable.Columns.Add("Standard");
                    summaryTable.Columns.Add("MainCourseName");
                    summaryTable.Columns.Add("Total Marks", typeof(int));
                    summaryTable.Columns.Add("Gain Marks", typeof(int));

                    var allData = Enumerable.Empty<DataRow>();
                    if (essr.Tables.Count > 1) allData = allData.Union(essr.Tables[1].AsEnumerable());
                    if (essr.Tables.Count > 2) allData = allData.Union(essr.Tables[2].AsEnumerable());
                    allData = allData.Union(pblReportDataTable.AsEnumerable());

                    var summaryData = allData
                           .GroupBy(row => new
                           {
                               Standard = row["Standard"].ToString(),
                               MainCourseName = row["MainCourseName"].ToString()
                           })
                         .Select(g => new
                         {
                             Standard = g.Key.Standard,
                             MainCourseName = g.Key.MainCourseName,
                             TotalMarks = 100,
                             GainMarks = g.Sum(row => row.Table.Columns.Contains("MarksObtain")
                                     ? (row["MarksObtain"] != DBNull.Value
                                         ? Convert.ToInt32(row["MarksObtain"])
                                         : 0)
                                     : 0)
                         }).ToList();

                    foreach (var item in summaryData)
                    {
                        summaryTable.Rows.Add(item.Standard, item.MainCourseName, item.TotalMarks, item.GainMarks);
                    }

                    var summarySheet = wb.Worksheets.Add("Summary");
                    summarySheet.Cell(1, 1).InsertTable(summaryTable);

                    // Save and Return File stream
                    using (MemoryStream stream = new MemoryStream())
                    {
                        wb.SaveAs(stream);
                        stream.Position = 0;
                        return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "StudentSummaryReport.xlsx");
                    }
                }
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
        }
        public class ReportRequestModel
        {
            public string studentIDstr { get; set; }
            public string instituteIDstr { get; set; }
        }
    }
}