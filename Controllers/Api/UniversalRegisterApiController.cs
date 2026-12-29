using DocumentFormat.OpenXml.InkML;
using DocumentFormat.OpenXml.Spreadsheet;
using HemFoundation.Common;
using HemFoundation.Data;
using HemFoundation.DTOs;
using HemFoundation.Migrations;
using HemFoundation.Models;
using HemFoundation.Models.Entities;
using HemFoundation.Models.Identity;
using HemFoundation.Services;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims; 

namespace HemFoundation.Controllers.Api
{
    [Route("api/universal")]
    [ApiController]
    public class UniversalRegisterApiController : ControllerBase
    {
        // =========================================================
        // DEPENDENCY FIELDS
        // =========================================================

        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly RoleManager<IdentityRole> _roleManager;
        private readonly IWebHostEnvironment _env;
        private readonly SMSManager _smsManager;
        private readonly IFileStorageService _fileStorage;


        // =========================================================
        // CONSTRUCTOR
        // =========================================================

        public UniversalRegisterApiController(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            RoleManager<IdentityRole> roleManager,
            IWebHostEnvironment env,
            SMSManager smsManager,
            IFileStorageService fileStorage)
        {
            _context = context;
            _userManager = userManager;
            _roleManager = roleManager;
            _env = env;
            _smsManager = smsManager;
            _fileStorage = fileStorage;
        }

        private bool IsLoggedIn() =>
            HttpContext.Session.GetString("IsAdminLoggedIn") == "true" || (User.Identity?.IsAuthenticated ?? false);

        /// <summary>Digits-only mobile, names without special characters, and so on.</summary>
        private static string? CheckInput(UniversalRegisterDto m, string? guardianName, string? qualification,
                                          string? division, string? referredBy)
        {
            if (!InputRules.IsPersonName(m.FirstName))
                return "First name: use letters only (no digits or special characters).";
            if (!string.IsNullOrWhiteSpace(m.LastName) && !InputRules.IsPersonName(m.LastName))
                return "Last name: use letters only (no digits or special characters).";
            if (InputRules.NormalizeMobile(m.MobileNo) == null)
                return "Please enter a valid 10-digit mobile number (digits only).";
            if (!string.IsNullOrWhiteSpace(m.EmailID) && !InputRules.IsEmail(m.EmailID))
                return "Please enter a valid email address.";
            if (!string.IsNullOrWhiteSpace(m.OrganisationName) && !InputRules.IsOrgName(m.OrganisationName))
                return "Organisation / school name has characters that are not allowed.";
            if (!string.IsNullOrWhiteSpace(m.BranchName) && !InputRules.IsOrgName(m.BranchName))
                return "Branch name has characters that are not allowed.";
            if (!string.IsNullOrWhiteSpace(m.TypeOfOrganisation) && !InputRules.IsOrgName(m.TypeOfOrganisation, 80))
                return "Please choose a valid type of organisation.";
            if (!string.IsNullOrWhiteSpace(m.City) && !InputRules.IsPlace(m.City))
                return "City: use letters only.";
            if (!string.IsNullOrWhiteSpace(m.State) && !InputRules.IsPlace(m.State))
                return "State: use letters only.";
            if (!string.IsNullOrWhiteSpace(m.Pincode) && !InputRules.IsPincode(m.Pincode))
                return "PIN code must be 6 digits.";
            if (!InputRules.IsSafeText(m.Address))
                return "Address: the characters < and > are not allowed (max 300 characters).";
            if (!string.IsNullOrWhiteSpace(guardianName) && !InputRules.IsPersonName(guardianName, 100))
                return "Guardian name: use letters only (no digits or special characters).";
            if (!string.IsNullOrWhiteSpace(qualification) && !InputRules.IsOrgName(qualification, 100))
                return "Qualification has characters that are not allowed.";
            if (!InputRules.IsShortCode(division, 20))
                return "Division: use letters or digits only.";
            if (!InputRules.IsShortCode(referredBy, 50))
                return "Invalid referral.";
            return null;
        }

        [HttpPost("register")]
        public async Task<IActionResult> Register(
     [FromForm] UniversalRegisterDto model,
     [FromForm] string? referredBy,
     [FromForm] string? standard,
     [FromForm] string? division,
     [FromForm] string? guardianName,
     [FromForm] string? qualification,
     [FromForm] string? relationWithStudent,
     [FromForm] string? gender,
     [FromForm] string? role)
        {
            if (model.PortalId == 3)
            {
                ModelState.Remove(nameof(model.EmailID));
            }

            if (!ModelState.IsValid)
            {
                var errorMessages = ModelState.Values
                    .SelectMany(v => v.Errors)
                    .Select(e => e.ErrorMessage)
                    .FirstOrDefault() ?? "Please fill all required fields correctly.";

                return BadRequest(new { success = false, message = errorMessages });
            }

            // Someone already logged in (a school adding a student, etc.) is not asked for the picture code.
            bool loggedIn = IsLoggedIn();

            if (!loggedIn)
            {
                var captcha = HttpContext.RequestServices.GetRequiredService<HemFoundation.Services.Security.CaptchaService>();
                if (!captcha.Verify(Request.Form["captchaToken"], Request.Form["captchaCode"], out var captchaMessage))
                    return BadRequest(new { success = false, captcha = true, message = captchaMessage });
            }

            var inputError = CheckInput(model, guardianName, qualification, division, referredBy);
            if (inputError != null)
                return BadRequest(new { success = false, message = inputError });

            model.MobileNo = InputRules.NormalizeMobile(model.MobileNo)!;
            model.FirstName = model.FirstName.Trim();
            model.LastName = (model.LastName ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(model.EmailID)) model.EmailID = model.EmailID.Trim();

            string messagerolename = "";
            var portal = await _context.PortalMasters
                .FirstOrDefaultAsync(p => p.Id == model.PortalId && p.IsActive);

            if (portal == null)
                return BadRequest(new { success = false, message = "Invalid Portal selected." });

            // The role comes from the portal. Only a logged-in page may name one of the
            // roles it registers (student / teacher / volunteer); nobody can pick any other role.
            string[] pageRoles = { "WJ_Students", "WJ_Teacher", "HF_Volunteers" };
            string roleName = portal.PortalName;
            if (!string.IsNullOrWhiteSpace(role) && role != portal.PortalName)
            {
                if (!loggedIn || !pageRoles.Contains(role))
                    return BadRequest(new { success = false, message = "Invalid registration type." });
                roleName = role;
            }

            // Parent: the role may be named "HF_PARENT" or "Parent" — use the one that exists.
            if (HemFoundation.Common.Utility.IsParentRole(roleName))
            {
                roleName = await HemFoundation.Common.Utility.ResolveParentRoleAsync(_context) ?? roleName;
                if (string.IsNullOrEmpty(messagerolename)) messagerolename = "Parent";
            }

            bool roleExists = await HemFoundation.Common.Utility.CheckRoleExistsAsync(_context, roleName);
            if (!roleExists)
            {
                return BadRequest(new { success = false, message = $"Role '{roleName}' does not exist in system." });
            }

            string baseMobile = model.MobileNo.Trim();
            string uniqueUsername = baseMobile;

            int counter = 1;
            while (await HemFoundation.Common.Utility.CheckUsernameExistsAsync(_context, uniqueUsername))
            {
                uniqueUsername = $"{baseMobile}_{counter}";
                counter++;
            }

            string photoUrl = "-";
            if (model.ProfilePhoto != null && model.ProfilePhoto.Length > 0)
            {
                // Pictures only, up to 5 MB; the saved name never keeps the uploaded one.
                var photoExt = Path.GetExtension(model.ProfilePhoto.FileName).ToLowerInvariant();
                if (!new[] { ".jpg", ".jpeg", ".png", ".webp" }.Contains(photoExt))
                    return BadRequest(new { success = false, message = "The photo must be a JPG, PNG or WEBP picture." });
                if (model.ProfilePhoto.Length > 5 * 1024 * 1024)
                    return BadRequest(new { success = false, message = "The photo must be 5 MB or smaller." });

                string uploadsFolder = Path.Combine(_env.WebRootPath, "uploads", "profiles", roleName);
                if (!Directory.Exists(uploadsFolder))
                    Directory.CreateDirectory(uploadsFolder);

                string uniqueFileName = Guid.NewGuid().ToString("N") + photoExt;
                string filePath = Path.Combine(uploadsFolder, uniqueFileName);

                using (var fileStream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await model.ProfilePhoto.CopyToAsync(fileStream);
                }
                photoUrl = $"/uploads/profiles/{roleName}/{uniqueFileName}";
            }

            string aspNetUserId = await HemFoundation.Common.Utility.CreateIdentityUserRawAsync(_context, uniqueUsername, model.EmailID, baseMobile, roleName);
            string? genderCode = gender?.Trim().ToLower() switch
            {
                "male" or "m" => "1",
                "female" or "f" => "2",
                "other" or "o" => "3",
                _ => null
            };         

            var coreUser = new HemFoundation.Models.Entities.Users
            {
                FirstName = model.FirstName,
                LastName = model.LastName,
                Gender = gender?.Trim().ToUpper(),
                MobileNo = baseMobile,
                EmailID = model.EmailID,
                IsActive = true,
                CreatedBy = 1,


                CreatedDate = DateTime.Now,

                AspNetUserID = aspNetUserId,
                Password_ = baseMobile,
                RegisterFrom = "HemVirtue",
                CityName = model.City,
                Pincode = model.Pincode,
                AddressLine1 = model.Address,
                AddressLine3 = model.State,
                PhotoUrl = photoUrl
            };
            _context.Users.Add(coreUser);
            await _context.SaveChangesAsync();

            int generatedUserId = coreUser.UserID; 

            int? mappedInstituteId = null;
            int? currentUserId = HttpContext.Session.GetInt32("UserID");

            if (currentUserId == null || currentUserId == 0)
            {
                string? claimId = User.FindFirstValue(ClaimTypes.NameIdentifier);
                currentUserId = int.TryParse(claimId, out int parsed) ? parsed : 0;
            }
            if (!string.IsNullOrEmpty(currentUserId?.ToString()) && currentUserId > 0)
            {
                var inst = await _context.WJ_Institutes.FirstOrDefaultAsync(i => i.InstituteID == currentUserId);
                if (inst != null) mappedInstituteId = inst.InstituteID;
            }

            String roleNAME = HttpContext.Session.GetString("UserRole") ?? "NA";

            if (roleName == "WJ_School")
            {
                int refUserId = int.TryParse(referredBy, out var parsedRef) ? parsedRef : -1;
                var referralCode = await _context.WJ_ReferralCodes
                .Where(x => x.UserID == refUserId)
                .Select(x => x.ReferralCode)
                .FirstOrDefaultAsync();
                messagerolename = "School";
                var institute = new WJ_Institutes
                {
                    InstituteID = generatedUserId,

                    InstituteType = "School",

                    Name = model.OrganisationName ?? "N/A",

                    TypeOfOrganisation = model.TypeOfOrganisation ?? "N/A",

                    ProfileUrl = uniqueUsername,

                    IsActive = true,

                    IsVerify = true,

                    ReferralCode = referralCode
                };

                _context.WJ_Institutes.Add(institute);
            }
            else if (roleName == "WJ_Students")
            {
                messagerolename = "Student";
                var student = new WJ_Students
                {
                    StudentID = generatedUserId,
                    Standard = standard,
                    Division = division,
                    GardianName = guardianName,
                    ReferralCode = referredBy,
                    RegistrationAmount = 1000,
                    ProfileUrl = uniqueUsername,
                    IsActive = true,
                    IsPaid = false,
                    SharingPermission = false
                };

                _context.WJ_Students.Add(student);

                if (!string.IsNullOrEmpty(referredBy))
                {
                    var refCodeRecord = await _context.WJ_ReferralCodes
                        .FirstOrDefaultAsync(rc =>
                            rc.ReferralCode == referredBy &&
                            rc.IsActive == true);

                    if (refCodeRecord != null)
                    {
                        int referralUserId = refCodeRecord.UserID ?? 0;

                        bool isInstitute = await _context.WJ_Institutes
                            .AnyAsync(i => i.InstituteID == referralUserId);

                        if (isInstitute)
                        {
                            _context.WJ_StudentAssociates.Add(
                                new WJ_StudentAssociates
                                {
                                    StudentID = generatedUserId,
                                    InstituteID = referralUserId,
                                    IsPrimaryAssociate = true
                                });
                        }
                    }
                }
                else if (mappedInstituteId.HasValue &&
                         mappedInstituteId.Value > 0)
                {
                    _context.WJ_StudentAssociates.Add(
                        new WJ_StudentAssociates
                        {
                            StudentID = generatedUserId,
                            InstituteID = mappedInstituteId.Value,
                            IsPrimaryAssociate = true
                        });
                }
            }
            else if (roleName == "WJ_Teacher")
            {
                messagerolename = "Teacher";
                var teacher = new WJ_Teacher
                {
                    TeacherID = generatedUserId,
                    Standard = standard,
                    Division = division,
                    ProfileUrl = uniqueUsername
                };

                _context.WJ_Teachers.Add(teacher);

                if (mappedInstituteId.HasValue &&
                    mappedInstituteId.Value > 0)
                {
                    _context.WJ_TeacherAssociates.Add(
                        new WJ_TeacherAssociates
                        {
                            TeacherID = generatedUserId,
                            InstituteID = mappedInstituteId.Value,
                            IsPrimaryAssociate = true
                        });
                }
            }
            else if (roleName == "WJ_Affiliate")
            {
                messagerolename = "Affiliate";
                var affiliate = new WJ_Institutes
                {
                    InstituteID = generatedUserId,

                    SocialOrgName = model.OrganisationName ?? "N/A",

                    TypeOfOrganisation = model.TypeOfOrganisation ?? "N/A",

                    ProfileUrl = uniqueUsername,

                    InstituteType = "Affiliate",

                    IsActive = true,

                    IsVerify = false
                };

                _context.WJ_Institutes.Add(affiliate);

                var affrefcode = new WJ_ReferralCodes
                {
                    ReferralCode = "A" + generatedUserId,
                    UserID = generatedUserId,
                    IsActive=true

                };
                _context.WJ_ReferralCodes.Add(affrefcode);

            }
            else if (roleName == "HF_Volunteers")
            {
                messagerolename = "Volunteer";

                int associateintid = 0;
                int associateaffiliate = 0;

                if (roleNAME == "WJ_School")
                {
                    associateintid = currentUserId ?? 0;
                }
                else if (roleNAME == "WJ_Affiliate")
                {
                    associateaffiliate = currentUserId ?? 0;
                }

                // If AffiliateId is not directly available,
                // get AffiliateId using InstituteId -> ReferralCode -> UserID
                if (associateaffiliate == 0 && associateintid > 0)
                {
                    associateaffiliate =
                        (from institute in _context.WJ_Institutes
                         join referral in _context.WJ_ReferralCodes
                             on institute.ReferralCode equals referral.ReferralCode
                         where institute.InstituteID == associateintid
                         select referral.UserID)
                        .FirstOrDefault() ?? 0;
                }

                var volunteer = new Volunteer
                {
                    Id = generatedUserId,

                    FirstName = model.FirstName,
                    LastName = model.LastName,
                    MobileNo = model.MobileNo,
                    Email = model.EmailID,

                    InstituteId = associateintid,
                    AffiliateId = associateaffiliate,

                    AspNetUserId = aspNetUserId,
                    Password_ = model.MobileNo,

                    IsActive = true,
                    IsDeleted = false
                };

                _context.Volunteers.Add(volunteer);
            }

            await _context.SaveChangesAsync();

            try
            {
               
                if (!string.IsNullOrEmpty(baseMobile))
                {
                    _smsManager.StudentRegistration(baseMobile, model.FirstName, uniqueUsername, baseMobile);
                    if (roleName == "WJ_Students")
                    {
                       
                    }
                    else
                    {
                        
                    }
                }

                if (!string.IsNullOrEmpty(model.EmailID))
                {
                    var studentRegObj = new StudentRegistration
                    {
                        FirstName = model.FirstName,
                        LastName = model.LastName,
                        EmailID = model.EmailID,
                        UserName = uniqueUsername,
                        Password = baseMobile,
                        MobileNo = baseMobile
                    };
                    Utility.StudentRegistration(studentRegObj);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("Notification dispatch failed: " + ex.ToString());
            }

            return Ok(new { success = true, message = $"{messagerolename} registered successfully!" });
        }
        [NonAction] // old copy: no route, so it cannot be called
        public async Task<IActionResult> Registerold(
            [FromForm] UniversalRegisterDto model,
            [FromForm] string? referredBy,
            [FromForm] string? standard,
            [FromForm] string? division,
            [FromForm] string? guardianName,
            [FromForm] string? qualification,
            [FromForm] string? relationWithStudent,
            [FromForm] string? gender)
        {
            if (!ModelState.IsValid)
            {
                var errorMessages = ModelState.Values
                    .SelectMany(v => v.Errors)
                    .Select(e => e.ErrorMessage)
                    .FirstOrDefault() ?? "Please fill all required fields correctly.";

                return BadRequest(new { success = false, message = errorMessages });
            }

            var portal = await _context.PortalMasters
                .FirstOrDefaultAsync(p => p.Id == model.PortalId && p.IsActive);

            if (portal == null)
                return BadRequest(new { success = false, message = "Invalid Portal selected." });

            string roleName = portal.PortalName;

            if (!await _roleManager.RoleExistsAsync(roleName))
                return BadRequest(new { success = false, message = $"Role '{roleName}' does not exist in system." });

            string baseMobile = model.MobileNo.Trim();
            string uniqueUsername = baseMobile;

            // Duplicate mobile number safe username generator
            int counter = 1;
            while (await _userManager.FindByNameAsync(uniqueUsername) != null)
            {
                uniqueUsername = $"{baseMobile}_{counter}";
                counter++;
            }

            string photoUrl = "-";
            if (model.ProfilePhoto != null && model.ProfilePhoto.Length > 0)
            {
                string uploadsFolder = Path.Combine(_env.WebRootPath, "uploads", "profiles", roleName);
                if (!Directory.Exists(uploadsFolder))
                    Directory.CreateDirectory(uploadsFolder);

                string uniqueFileName = Guid.NewGuid().ToString() + "_" + model.ProfilePhoto.FileName;
                string filePath = Path.Combine(uploadsFolder, uniqueFileName);

                using (var fileStream = new FileStream(filePath, FileMode.Create))
                {
                    await model.ProfilePhoto.CopyToAsync(fileStream);
                }
                photoUrl = $"/uploads/profiles/{roleName}/{uniqueFileName}";
            }

            var appUser = new ApplicationUser
            {
                UserName = uniqueUsername,
                Email = model.EmailID,
                FullName = $"{model.FirstName} {model.LastName}",
                PhoneNumber = baseMobile,
                EmailConfirmed = true
            };

            var result = await _userManager.CreateAsync(appUser, baseMobile);
            if (!result.Succeeded)
            {
                var errors = string.Join(", ", result.Errors.Select(e => e.Description));
                return BadRequest(new { success = false, message = errors });
            }

            await _userManager.AddToRoleAsync(appUser, roleName);
            int? mappedInstituteId = null;
            string? currentUserId = HttpContext.Session.GetString("UserId") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!string.IsNullOrEmpty(currentUserId))
            {
                var inst = await _context.Institutes.FirstOrDefaultAsync(i => i.AspNetUserID == currentUserId);
                if (inst != null) mappedInstituteId = inst.InstituteID;
            }

            // Role-wise saving logic
            if (roleName == "Affiliate")
            {
                long count = await _context.Affiliates.CountAsync() + 1;
                var affiliate = new Affiliate
                {
                    UserCode = $"AFF{count:D3}",
                    OrganisationName = model.OrganisationName ?? "N/A",
                    TypeOfOrganisation = model.TypeOfOrganisation ?? "N/A",
                    FirstName = model.FirstName,
                    LastName = model.LastName,
                    MobileNo = baseMobile,
                    EmailID = model.EmailID,
                    AddressLine1 = model.Address,
                    BranchName = model.BranchName,
                    City = model.City,
                    State = model.State,
                    Pincode = model.Pincode,
                    AspNetUserID = appUser.Id,
                    RegisterFrom = roleName,
                    Password_ = baseMobile,
                    PhotoUrl = photoUrl,
                    IsActive = true,
                    CreatedDate = DateTime.UtcNow
                };
                _context.Affiliates.Add(affiliate);
            }
            else if (roleName == "School")
            {
                var institute = new Institute
                {
                    InstituteType = "School",
                    Name = model.OrganisationName ?? "N/A",
                    TypeOfOrganisation = model.TypeOfOrganisation ?? "N/A",
                    FirstName = model.FirstName,
                    LastName = model.LastName,
                    MobileNo = baseMobile,
                    EmailID = model.EmailID,
                    Address = model.Address,
                    BranchName = model.BranchName,
                    City = model.City,
                    State = model.State,
                    Pincode = model.Pincode,
                    ProfileUrl = photoUrl,
                    AspNetUserID = appUser.Id,
                    ReferredByAffiliateId = referredBy,
                    IsActive = true,
                    IsVerify = false,
                    CreatedDate = DateTime.UtcNow
                };
                _context.Institutes.Add(institute);
            }
            else if (roleName == "Student")
            {
                var student = new Student
                {
                    InstituteID = mappedInstituteId, 
                    Standard = standard,
                    Division = division,
                    GardianName = guardianName,
                    GuardianEmailID = model.EmailID,
                    GuardianMobileNo = baseMobile,
                    FirstName = model.FirstName,
                    LastName = model.LastName,
                    AspNetUserID = appUser.Id,
                    PhotoUrl = photoUrl,
                    IsActive = true,
                    CreatedDate = DateTime.UtcNow
                };
                _context.Students.Add(student);
            }
            else if (roleName == "Teacher")
            {
                var teacher = new Teacher
                {
                    InstituteID = mappedInstituteId, 
                    FirstName = model.FirstName,
                    LastName = model.LastName,
                    MobileNo = baseMobile,
                    EmailID = model.EmailID,
                    Qualification = qualification ?? "Not Specified",
                    Address = model.Address,
                    City = model.City,
                    State = model.State,
                    Pincode = model.Pincode,
                    PhotoUrl = photoUrl,
                    AspNetUserID = appUser.Id,
                    IsActive = true,
                    CreatedDate = DateTime.UtcNow
                };
                _context.Teachers.Add(teacher);
            }
            else if (roleName == "Parent")
            {
                var parent = new Parent
                {
                    FirstName = model.FirstName,
                    LastName = model.LastName,
                    MobileNo = baseMobile,
                    EmailID = model.EmailID,
                    RelationWithStudent = relationWithStudent ?? "Guardian",
                    Address = model.Address,
                    City = model.City,
                    State = model.State,
                    Pincode = model.Pincode,
                    PhotoUrl = photoUrl,
                    AspNetUserID = appUser.Id,
                    IsActive = true,
                    CreatedDate = DateTime.UtcNow
                };
                _context.Parents.Add(parent);
            }

            await _context.SaveChangesAsync();

            return Ok(new { success = true, message = $"{roleName} registered successfully!" });
        }
        [HttpGet("affiliates-list")]
        public async Task<IActionResult> GetAffiliatesList()
        {
            var list = await _context.View_HF_Affiliate
                .AsNoTracking()
                .Where(x => x.SchoolCount >= 5)
                .Where(x => _context.ActiveUserIds().Contains(x.InstituteID))   // inactive affiliates are not listed
                .Select(x => new
                {
                    id = x.InstituteID,
                    name = (x.FirstName ?? "") + " " + (x.LastName ?? "")
                })
                .Distinct()
                .OrderBy(x => x.name)
                .ToListAsync();

            return Ok(list);
        }

        [HttpGet("standards-list")]
        public async Task<IActionResult> GetStandardsList()
        {
            var list = await _context.StandardMasters
                .Where(s => s.IsActive)
                .OrderBy(s => s.DisplayOrder)
                .Select(s => new { id = s.StandardName, name = s.StandardName })
                .ToListAsync();
            return Ok(list);
        }

        [HttpPost("bulk-upload")]
        public async Task<IActionResult> BulkUpload(
    [FromForm] IFormFile excelFile,
    [FromForm] string uploadType)
        {
            // Creating many users at once is only for a logged-in school / admin.
            if (!IsLoggedIn())
                return StatusCode(401, new { success = false, message = "Please log in again." });

            if (excelFile == null || excelFile.Length == 0)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Please select a valid Excel file."
                });
            }

            string extension = Path.GetExtension(excelFile.FileName).ToLowerInvariant();

            if (extension != ".xlsx" && extension != ".xls")
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Only Excel files (.xlsx or .xls) are allowed."
                });
            }

            if (string.IsNullOrWhiteSpace(uploadType))
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Upload type is required."
                });
            }

            int? currentUserId = HttpContext.Session.GetInt32("UserID");

            if (currentUserId == null || currentUserId == 0)
            {
                string? claimId = User.FindFirstValue(ClaimTypes.NameIdentifier);

                currentUserId = int.TryParse(
                    claimId,
                    out int parsed
                ) ? parsed : 0;
            }

            if (currentUserId == null || currentUserId == 0)
            {
                return Unauthorized(new
                {
                    success = false,
                    message = "User not logged in."
                });
            }

            var institute = await _context.SchoolProfileDetails
                .FirstOrDefaultAsync(i => i.instituteid == currentUserId);

            if (institute == null)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Authorized school institute not found."
                });
            }



            try
            {
                string folderPath = $"Uploads/BulkUploads/{institute.instituteid}";

                var uploadResult = await _fileStorage.UploadAsync(
                    excelFile,
                    folderPath
                );

                if (uploadResult == null)
                {
                    return StatusCode(500, new
                    {
                        success = false,
                        message = "File storage service returned null."
                    });
                }

                if (!uploadResult.success)
                {
                    return StatusCode(500, new
                    {
                        success = false,
                        message = uploadResult.message
                    });
                }

                if (string.IsNullOrWhiteSpace(uploadResult.filePath))
                {
                    return StatusCode(500, new
                    {
                        success = false,
                        message = "File uploaded but file path was empty."
                    });
                }

                // DB save
                var log = new BulkUploadLog
                {
                    InstituteID = institute.instituteid,
                    UploadType = uploadType,
                    FileName = excelFile.FileName,
                    FilePath = uploadResult.filePath,
                    TotalRecords = 0,
                    Status = "Uploaded Successfully",
                    UploadedDate = DateTime.UtcNow
                };

                _context.BulkUploadLogs.Add(log);

                await _context.SaveChangesAsync();

                string schoolName = string.IsNullOrWhiteSpace(institute.institute_name) ? "School " + institute.instituteid : institute.institute_name!;
                await HemFoundation.Services.Notifications.AdminAlerts.SendAsync(HttpContext, "bulk_upload",
                    $"bulk-upload:school:{log.LogID}",
                    $"Bulk upload from {schoolName}",
                    $"{schoolName} (school) uploaded a {uploadType} bulk file \"{excelFile.FileName}\" on {HemFoundation.Services.Notifications.NotificationService.NowIst():dd MMM yyyy, hh:mm tt}. Status: {log.Status}.",
                    $"/admin/ManageBulkReport?log={log.LogID}", institute.instituteid, schoolName);

                return Ok(new
                {
                    success = true,
                    message = $"{uploadType}s Excel file uploaded and saved successfully!",
                    filePath = uploadResult.filePath,
                    fileName = uploadResult.fileName
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "File upload failed.",
                    error = ex.Message,
                    innerError = ex.InnerException?.Message
                });
            }
        }

        //[HttpPost("bulk-upload")]
        //public async Task<IActionResult> BulkUpload([FromForm] IFormFile excelFile, [FromForm] string uploadType)
        //{
        //    if (excelFile == null || excelFile.Length == 0)
        //        return BadRequest(new { success = false, message = "Please select a valid Excel file." });
        //    string extension = Path.GetExtension(excelFile.FileName).ToLowerInvariant();
        //    if (extension != ".xlsx" && extension != ".xls")
        //    {
        //        return BadRequest(new { success = false, message = "Only Excel files (.xlsx or .xls) are allowed." });
        //    }
        //    int? currentUserId = HttpContext.Session.GetInt32("UserID");

        //    if (currentUserId == null || currentUserId == 0)
        //    {
        //        // Fall back to claims if session is missing
        //        string? claimId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        //        currentUserId = int.TryParse(claimId, out int parsed) ? parsed : 0;
        //    }

        //    if (currentUserId == null || currentUserId == 0)
        //    {
        //        return Unauthorized(new { success = false, message = "User not logged in." });
        //    }

        //    var institute = await _context.SchoolProfileDetails.FirstOrDefaultAsync(i => i.instituteid == currentUserId);

        //    if (institute == null)
        //        return BadRequest(new { success = false, message = "Authorized school institute not found." });

        //    string uploadsFolder = Path.Combine(_env.WebRootPath, "uploads", "bulkUploads");
        //    if (!Directory.Exists(uploadsFolder)) Directory.CreateDirectory(uploadsFolder);

        //    string uniqueFileName = $"{institute.institute_name?.Replace(" ", "_")}_{uploadType}_{DateTime.UtcNow:yyyyMMdd_HHmmss}{Path.GetExtension(excelFile.FileName)}";
        //    string filePath = Path.Combine(uploadsFolder, uniqueFileName);

        //    using (var stream = new FileStream(filePath, FileMode.Create))
        //    {
        //        await excelFile.CopyToAsync(stream);
        //    }

        //    var log = new BulkUploadLog
        //    {
        //        InstituteID = institute.instituteid,
        //        UploadType = uploadType,
        //        FileName = excelFile.FileName,
        //        FilePath = $"/uploads/bulkUploads/{uniqueFileName}",
        //        TotalRecords = 0,
        //        Status = "Uploaded Successfully",
        //        UploadedDate = DateTime.UtcNow
        //    };

        //    _context.BulkUploadLogs.Add(log);
        //    await _context.SaveChangesAsync();

        //    return Ok(new { success = true, message = $"{uploadType}s Excel file uploaded and saved successfully! Users will be updated in next 24 hr." });
        //}

        [HttpGet("download-sample/{fileType}")]
        public IActionResult DownloadSample(string fileType)
        {
            
            string fileName = fileType?.ToLowerInvariant() switch
            {
                "teacher" => "SampleTeacherRegistration.xlsx",
                "volunteer" => "SampleVolunteerRegistration.xlsx",
                _ => "SampleStudentRegistration.xlsx" 
            };
            var filePath = Path.Combine(_env.WebRootPath, "images", "bulkUploadSample", fileName);

            if (!System.IO.File.Exists(filePath))
                return NotFound(new { success = false, message = "Sample file not found on server." });

            var mimeType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
            return PhysicalFile(filePath, mimeType, fileName);
        }

        [HttpGet("school-lists")]
        public async Task<IActionResult> GetSchoolLists()
        {
           
            int? currentUserId = HttpContext.Session.GetInt32("UserID");

            if (currentUserId == null || currentUserId == 0)
            {
                string? claimId = User.FindFirstValue(ClaimTypes.NameIdentifier);
                currentUserId = int.TryParse(claimId, out int parsed) ? parsed : 0;
            }

            if (currentUserId == null || currentUserId == 0)
            {
                return Unauthorized(new { success = false, message = "User not logged in." });
            }
            //var institute = await _context.view_wj_institutes.FirstOrDefaultAsync(i => i.instituteid == currentUserId);

            var institutes = await _context.view_wj_instituteslist.AsNoTracking().Where(i => i.instituteid == currentUserId).Take(1).ToListAsync();

            var institute = institutes.FirstOrDefault();
            if (institute == null) return BadRequest(new { success = false, message = "Unauthorized school user." });

            var students = await _context.hf_view_studentsdetails.Where(s => s.InstituteID == institute.instituteid && s.IsActive == true).ToListAsync();
            var teachers = await _context.ViewHfTeacherDetails.Where(t => t.InstituteID == institute.instituteid && t.IsActive == true).ToListAsync();
            var logs = await _context.BulkUploadLogs.Where(l => l.InstituteID == institute.instituteid).OrderByDescending(l => l.UploadedDate).ToListAsync();

            var volunteers = new List<VolunteerWithUsernameDto>();
            using (var command = _context.Database.GetDbConnection().CreateCommand())
            {
                command.CommandText = @"
                    SELECT v.*, a.username,u.cityname 
                        FROM public.""Volunteers"" v
                         JOIN public.users u ON v.""Id"" = u.userid
                        JOIN public.aspnetusers a ON v.""AspNetUserId"" = a.id
                        WHERE v.""IsDeleted"" = false and v.""InstituteId""=@instituteId";

                var parameter = command.CreateParameter();
                parameter.ParameterName = "@instituteId";
                parameter.Value = institute.instituteid;
                command.Parameters.Add(parameter);

                await _context.Database.OpenConnectionAsync();
                using (var reader = await command.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        volunteers.Add(new VolunteerWithUsernameDto
                        {
                            // Map your properties here as needed
                            Username = reader["username"]?.ToString(),
                            Password_ = reader["password_"]?.ToString(),
                            AspNetUserId = reader["username"]?.ToString(),
                            AffiliateId = Convert.ToInt32(reader["affiliateId"]?.ToString()),
                            InstituteId = Convert.ToInt32(reader["instituteId"]?.ToString()),
                            FirstName = reader["firstName"]?.ToString(),
                            LastName = reader["lastName"]?.ToString(),
                            Email= reader["email"]?.ToString(),
                            MobileNo= reader["mobileNo"]?.ToString(),
                            ID= Convert.ToInt32(reader["Id"]?.ToString()),
                            CityName= reader["cityname"]?.ToString(),


                        });

                    }
                }
            }

            return Ok(new { success = true, students, teachers, logs, volunteers });
        }
    }
}