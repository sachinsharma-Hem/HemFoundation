using HemFoundation.Common;
using HemFoundation.Data;
using HemFoundation.Models;
using HemFoundation.Models.Entities;
using HemFoundation.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Data;
using System.Security.Claims;

namespace HemFoundation.Controllers.Api
{
    /// <summary>
    /// [Authorize]
    /// </summary>
    [Route("api/school")]
    [ApiController]
    public class SchoolApiController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly string _connectionString;
        private readonly IConfiguration _configuration;
        private readonly IFileStorageService _fileStorage;

        public SchoolApiController(
            ApplicationDbContext context,
            IConfiguration configuration,
            IFileStorageService fileStorage)
        {
            _context = context;
            _configuration = configuration;
            _connectionString = _configuration.GetConnectionString("DefaultConnection")
                ?? throw new InvalidOperationException("DefaultConnection is not configured.");
            _fileStorage = fileStorage;
        }

        private int GetLoggedInUserId()
        {
            int? sessionId = HttpContext.Session.GetInt32("UserID");
            if (sessionId.HasValue && sessionId.Value > 0)
                return sessionId.Value;

            string? claimId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            return int.TryParse(claimId, out int parsed) && parsed > 0 ? parsed : 0;
        }

        [HttpGet("stats")]
        public async Task<IActionResult> GetSchoolStats()
        {
            int userId = GetLoggedInUserId();
            if (userId == 0)
                return Unauthorized(new { success = false, message = "User not logged in." });

            var institute = await (from i in _context.SchoolProfileDetails
                                   join u in _context.Users on i.instituteid equals u.UserID
                                   where u.UserID == userId
                                   select i).FirstOrDefaultAsync();

            if (institute == null)
                return NotFound(new { success = false, message = "Institute profile not found for this user." });

            return Ok(new
            {
                success = true,
                instituteName = institute.institute_name,
                isVerified = institute.isverify,
                studentsCount = institute.associatedstudents
            });
        }

        [HttpGet("ChangeStandard")]
        public async Task<IActionResult> ChangeStandard(int studentId, string standard, string division)
        {
            try
            {
                if (studentId <= 0 || string.IsNullOrWhiteSpace(standard))
                {
                    return BadRequest(new { Success = false, Message = "Invalid student or standard.", Data = (object?)null });
                }

                await using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                const string query = "UPDATE wj_students SET standard = @Standard, division = @Division WHERE studentid = @StudentId";
                await using var cmd = new NpgsqlCommand(query, conn);
                cmd.Parameters.AddWithValue("@Standard", standard.Trim());
                cmd.Parameters.AddWithValue("@Division", (object?)division?.Trim() ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@StudentId", studentId);

                int rowsAffected = await cmd.ExecuteNonQueryAsync();
                if (rowsAffected > 0)
                {
                    return Ok(new { Success = true, Message = "Standard Changed Successfully" });
                }

                return NotFound(new { Success = false, Message = "Student not found or update failed.", Data = (object?)null });
            }
            catch
            {
                return StatusCode(500, new { Success = false, Message = "Unable to update standard.", Data = (object?)null });
            }
        }

        [HttpGet("UnmapStudent")]
        public async Task<IActionResult> UnmapStudent(int studentId)
        {
            try
            {
                if (studentId <= 0)
                {
                    return BadRequest(new { Success = false, Message = "Invalid Student ID.", Data = (object?)null });
                }

                await using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

                await using (var cmd = new NpgsqlCommand("CALL public.hf_sp_unmapstudents(@StudentId)", conn))
                {
                    cmd.Parameters.AddWithValue("@StudentId", studentId);
                    await cmd.ExecuteNonQueryAsync();
                }

                const string query = @"
                    SELECT 
                        TRIM(COALESCE(st.firstname, '') || ' ' || COALESCE(st.lastname, '')) AS studentname,
                        st.mobileno AS studentmobile,
                        st.emailid AS studentemail,
                        ins.""Name"" AS schoolname,
                        iu.emailid AS schoolemail,
                        iu.mobileno AS schoolmobileno 
                    FROM users st             
                    LEFT JOIN wj_studentassociates ass ON st.userid = ass.studentid             
                    LEFT JOIN wj_institutes ins ON ass.instituteid = ins.instituteid             
                    LEFT JOIN users iu ON ins.instituteid = iu.userid             
                    WHERE st.userid = @StudentId";

                DataTable dt = new DataTable();
                await using (var cmd = new NpgsqlCommand(query, conn))
                {
                    cmd.Parameters.AddWithValue("@StudentId", studentId);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    dt.Load(reader);
                }

                if (dt.Rows.Count == 0)
                {
                    return NotFound(new { Success = false, Message = "No student data found.", Data = (object?)null });
                }

                var row = dt.Rows[0];
                string studentName = row["studentname"]?.ToString() ?? "";
                string studentEmail = row["studentemail"]?.ToString() ?? "";
                string schoolName = row["schoolname"]?.ToString() ?? "";
                string schoolEmail = row["schoolemail"]?.ToString() ?? "";

                string subject = $"Notice: Unmapping from {schoolName}";
                string message = $"Dear {studentName},\n\n" +
                                 $"You have been unmapped from your school '{schoolName}'. " +
                                 $"Please contact your school admin for clarification.\n\n" +
                                 "Thank you,\nHem Virtues Team";

                string schoolMessage = $"Dear {schoolName},\n\n" +
                                       $"Student '{studentName}' has been unmapped from your school.\n\n" +
                                       "Regards,\nHem Virtues System";

                if (!string.IsNullOrWhiteSpace(studentEmail))
                {
                    EmailManager.SendEmailAws(studentEmail, subject, message, null, "", "");
                }

                if (!string.IsNullOrWhiteSpace(schoolEmail))
                {
                    EmailManager.SendEmailAws(schoolEmail, subject, schoolMessage, null, "", "");
                }

                return Ok(new { Success = true, Message = "Student unmapped successfully.", Data = "Student Unmapped" });
            }
            catch
            {
                return StatusCode(500, new { Success = false, Message = "Unable to unmap student.", Data = (object?)null });
            }
        }

        [HttpGet("UnmapTeacher")]
        public async Task<IActionResult> UnmapTeacher(int teacherid)
        {
            try
            {
                if (teacherid <= 0)
                {
                    return BadRequest(new { Success = false, Message = "Invalid Teacher ID.", Data = (object?)null });
                }

                await using var conn = new NpgsqlConnection(_connectionString);
                await conn.OpenAsync();

               

                const string query = @"
                    SELECT 
                        TRIM(COALESCE(st.firstname, '') || ' ' || COALESCE(st.lastname, '')) AS studentname,
                        st.mobileno AS studentmobile,
                        st.emailid AS studentemail,
                        ins.""Name"" AS schoolname,
                        iu.emailid AS schoolemail,
                        iu.mobileno AS schoolmobileno 
                    FROM users st             
                    LEFT JOIN wj_teacherassociates ass ON st.userid = ass.teacherid             
                    LEFT JOIN wj_institutes ins ON ass.instituteid = ins.instituteid             
                    LEFT JOIN users iu ON ins.instituteid = iu.userid             
                    WHERE st.userid = @StudentId";

                DataTable dt = new DataTable();
                await using (var cmd = new NpgsqlCommand(query, conn))
                {
                    cmd.Parameters.AddWithValue("@StudentId", teacherid);
                    await using var reader = await cmd.ExecuteReaderAsync();
                    dt.Load(reader);
                }

                if (dt.Rows.Count == 0)
                {
                    return NotFound(new { Success = false, Message = "No teacher data found.", Data = (object?)null });
                }
                await using (var cmd = new NpgsqlCommand("CALL public.hf_sp_unmapteacher(@StudentId)", conn))
                {
                    cmd.Parameters.AddWithValue("@StudentId", teacherid);
                    await cmd.ExecuteNonQueryAsync();
                }
                var row = dt.Rows[0];
                string studentName = row["studentname"]?.ToString() ?? "";
                string studentEmail = row["studentemail"]?.ToString() ?? "";
                string schoolName = row["schoolname"]?.ToString() ?? "";
                string schoolEmail = row["schoolemail"]?.ToString() ?? "";

                string subject = $"Notice: Unmapping from {schoolName}";
                string message = $"Dear {studentName},\n\n" +
                                 $"You have been unmapped from your school '{schoolName}'. " +
                                 $"Please contact your school admin for clarification.\n\n" +
                                 "Thank you,\nHem Virtues Team";

                string schoolMessage = $"Dear {schoolName},\n\n" +
                                       $"Teacher '{studentName}' has been unmapped from your school.\n\n" +
                                       "Regards,\nHem Virtues System";

                if (!string.IsNullOrWhiteSpace(studentEmail))
                {
                    EmailManager.SendEmailAws(studentEmail, subject, message, null, "", "");
                }

                if (!string.IsNullOrWhiteSpace(schoolEmail))
                {
                    EmailManager.SendEmailAws(schoolEmail, subject, schoolMessage, null, "", "");
                }

                return Ok(new { Success = true, Message = "Teacher unmapped successfully.", Data = "Teacher Unmapped" });
            }
            catch
            {
                return StatusCode(500, new { Success = false, Message = "Unable to unmap teacher.", Data = (object?)null });
            }
        }

        [HttpPost("SendPasswordUser")]
        public async Task<IActionResult> SendPasswordUser([FromForm] int id)
        {
            string result = "0";
            try
            {
                if (id > 0)
                {
                    await using var conn = new NpgsqlConnection(_connectionString);
                    await conn.OpenAsync();

                    const string query = @"
                        SELECT username, password_, mobileno, firstname 
                        FROM view_wj_students_detailsinfo 
                        WHERE studentid = @StudentID 
                        LIMIT 1";

                    string username = "", password = "", mobileNumber = "", name = "";

                    await using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@StudentID", id);
                        await using var reader = await cmd.ExecuteReaderAsync();
                        if (await reader.ReadAsync())
                        {
                            username = reader["username"]?.ToString() ?? "";
                            password = reader["password_"]?.ToString() ?? "";
                            mobileNumber = reader["mobileno"]?.ToString() ?? "";
                            name = reader["firstname"]?.ToString() ?? "";
                        }
                    }

                    if (!string.IsNullOrEmpty(mobileNumber) && !string.IsNullOrEmpty(username))
                    {
                        var smsManager = new SMSManager(_configuration);
                        smsManager.StudentRegistration(mobileNumber, name, username, password);
                        result = "1";
                    }
                }
            }
            catch
            {
                result = "0";
            }

            return new JsonResult(result);
        }

        [HttpPost("SendPasswordTeacher")]
        public async Task<IActionResult> SendPasswordTeacher([FromForm] int id)
        {
            string result = "0";
            try
            {
                if (id > 0)
                {
                    await using var conn = new NpgsqlConnection(_connectionString);
                    await conn.OpenAsync();

                    const string query = @"
                        SELECT username, password_, mobileno, firstname 
                        FROM view_hf_teacher_details 
                        WHERE teacherid = @StudentID 
                        LIMIT 1";

                    string username = "", password = "", mobileNumber = "", name = "";

                    await using (var cmd = new NpgsqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@StudentID", id);
                        await using var reader = await cmd.ExecuteReaderAsync();
                        if (await reader.ReadAsync())
                        {
                            username = reader["username"]?.ToString() ?? "";
                            password = reader["password_"]?.ToString() ?? "";
                            mobileNumber = reader["mobileno"]?.ToString() ?? "";
                            name = reader["firstname"]?.ToString() ?? "";
                        }
                    }

                    if (!string.IsNullOrEmpty(mobileNumber) && !string.IsNullOrEmpty(username))
                    {
                        var smsManager = new SMSManager(_configuration);
                        smsManager.StudentRegistration(mobileNumber, name, username, password);
                        result = "1";
                    }
                }
            }
            catch
            {
                result = "0";
            }

            return new JsonResult(result);
        }

        [HttpGet("assign-standards")]
        public async Task<IActionResult> AssignStandardsnonaut(int teacherId, string standard)
        {
            try
            {
                var teacherRecord = await _context.WJ_Teachers.FirstOrDefaultAsync(e => e.TeacherID == teacherId);

                if (teacherRecord != null)
                {
                    teacherRecord.Standard = standard;
                }
                else
                {
                    teacherRecord = new WJ_Teacher
                    {
                        TeacherID = teacherId,
                        Standard = standard
                    };
                    _context.WJ_Teachers.Add(teacherRecord);
                }

                await _context.SaveChangesAsync();

                return Ok(new
                {
                    success = true,
                    data = "Assign standards to teacher successfully",
                    message = "Assign standards to teacher successfully"
                });
            }
            catch
            {
                return StatusCode(500, new
                {
                    success = false,
                    data = "",
                    message = "Unable to assign standards to teacher."
                });
            }
        }

        [HttpGet("deleteteacher")]
        public IActionResult DeleteTeacher(int teacherID)
        {
            try
            {
                return Ok(new
                {
                    success = true,
                    data = "Teacher deleted successfully",
                    message = "Teacher deleted successfully"
                });
            }
            catch
            {
                return StatusCode(500, new
                {
                    success = false,
                    data = "",
                    message = "Unable to delete teacher."
                });
            }
        }

        [HttpPost("Dashboard/UploadPartnershipLetter")]
        [Consumes("multipart/form-data")]
        [RequestSizeLimit(15 * 1024 * 1024)]
        public async Task<IActionResult> UploadKnowledgePartnership(
            [FromForm(Name = "letterFile")] IFormFile UploadDoc)
        {
            try
            {
                int userId = GetLoggedInUserId();
                if (userId == 0)
                {
                    return Unauthorized(new { success = false, message = "User not logged in." });
                }

                var institute = await _context.WJ_Institutes
                    .FirstOrDefaultAsync(i => i.InstituteID == userId);

                if (institute == null)
                {
                    return NotFound(new { success = false, message = "Institute profile not found." });
                }

                int instituteId = institute.InstituteID;

                bool alreadyUploaded = await _context.KnowledgePartnersList
                    .AnyAsync(k => k.InstituteID == instituteId && k.FileUrl != null);

                if (alreadyUploaded)
                {
                    return BadRequest(new { success = false, message = "You have already uploaded Partnership Letter." });
                }

                if (UploadDoc == null || UploadDoc.Length == 0)
                {
                    return BadRequest(new { success = false, message = "Please select a valid file." });
                }

                var extension = Path.GetExtension(UploadDoc.FileName).ToLowerInvariant();
                string[] allowedExtensions = [".jpg", ".jpeg", ".png", ".txt", ".pdf"];

                if (!allowedExtensions.Contains(extension))
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "Only .jpg, .jpeg, .png, .txt and .pdf extension files are allowed to upload."
                    });
                }

                if (UploadDoc.Length > 10 * 1024 * 1024)
                {
                    return BadRequest(new { success = false, message = "File size must not exceed 10 MB." });
                }

                string rawInstituteName = string.IsNullOrWhiteSpace(institute.Name)
                    ? "School"
                    : institute.Name.Trim();

                string sanitizedInstituteName = string.Concat(rawInstituteName.Where(char.IsLetterOrDigit));
                if (string.IsNullOrEmpty(sanitizedInstituteName))
                    sanitizedInstituteName = "School";

                string folderName = $"{instituteId}_{sanitizedInstituteName}";
                string dynamicFolderPath = $"Uploads/KnowledgePartnerships/{folderName}";

                // Upload via hardened InHouseFileStorageService (magic-byte validation, HMAC, domain/IP, SSL fail-open)
                var uploadResult = await _fileStorage.UploadAsync(UploadDoc, dynamicFolderPath);
                if (uploadResult == null || !uploadResult.success || string.IsNullOrWhiteSpace(uploadResult.filePath))
                {
                    return StatusCode(500, new
                    {
                        success = false,
                        message = uploadResult?.message ?? "Failed to upload file to the in-house server storage."
                    });
                }

                var partnerRecord = new KnowledgePartnersList
                {
                    InstituteID = instituteId,
                    InstituteName = rawInstituteName,
                    FileUrl = uploadResult.filePath
                };

                _context.KnowledgePartnersList.Add(partnerRecord);
                await _context.SaveChangesAsync();

                return Ok(new
                {
                    success = true,
                    message = extension is ".jpg" or ".jpeg" or ".png"
                        ? "Image Uploaded Successfully!!!!...."
                        : "File Uploaded Successfully!!!!....",
                    fileUrl = uploadResult.filePath,
                    fileName = uploadResult.fileName
                });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { success = false, message = ex.Message });
            }
            catch
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "An error occurred while uploading the partnership letter."
                });
            }
        }
    }
}