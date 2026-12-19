using HemFoundation.Common;
using HemFoundation.Data;
using HemFoundation.Models.Entities;
using HemFoundation.Models.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace HemFoundation.Controllers.Api
{
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [Authorize]
    [ApiController]
    [Route("api/profile")]
    public class ProfileApiController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IWebHostEnvironment _env;

        public ProfileApiController(ApplicationDbContext context, UserManager<ApplicationUser> userManager, IWebHostEnvironment env)
        {
            _context = context;
            _userManager = userManager;
            _env = env;
        }

        // ------------------------------------------------------------------
        // Admin-panel accounts ("Admins" table). Their token's NameIdentifier is "Admins"."Id",
        // not an aspnetusers id, so the portal-user code below cannot find them.
        // ------------------------------------------------------------------

        /// <summary>The logged-in admin-panel account, or null for a portal user.</summary>
        private async Task<Admin?> PanelAdminAsync(string? claimId)
        {
            if (string.IsNullOrEmpty(claimId) || !long.TryParse(claimId, out long adminId)) return null;

            string? sessionAdmin = HttpContext.Session.GetString("AdminId");
            bool isAdminSession = sessionAdmin == claimId;
            // Without a session (e.g. it expired) a numeric id that is no portal login is an admin.
            if (!isAdminSession && (!string.IsNullOrEmpty(sessionAdmin) || await _userManager.FindByIdAsync(claimId) != null))
                return null;

            return await _context.Admins.FirstOrDefaultAsync(a => a.Id == adminId && a.IsActive && !a.IsDeleted);
        }

        private static string GenderName(int? id) => id switch { 1 => "Male", 2 => "Female", 3 => "Other", _ => "" };
        private static int? GenderId(string? name) => (name ?? "").Trim().ToUpperInvariant() switch
        {
            "MALE" or "M" => 1, "FEMALE" or "F" => 2, "OTHER" or "O" => 3, _ => null
        };

        private async Task<IActionResult> AdminDetailsAsync(Admin admin)
        {
            // Admins made from a portal user also have a users row (gender, photo).
            var linked = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.AspNetUserID == admin.IdentityUserId);
            string gender = GenderName(admin.GenderId);
            if (gender == "" && linked?.Gender != null)
                gender = GenderName(GenderId(linked.Gender)) is var g && g != "" ? g : linked.Gender;
            string photo = !string.IsNullOrEmpty(admin.ProfileImage) ? admin.ProfileImage
                         : !string.IsNullOrEmpty(linked?.PhotoUrl) ? linked!.PhotoUrl! : "/uploads/profiles/default-avatar.png";
            string role = admin.IsSuperAdmin ? "Super Admin" : (HttpContext.Session.GetString("UserRole") ?? "Admin");

            return Ok(new
            {
                success = true,
                role,
                isAdminAccount = true,
                user = new
                {
                    Id = admin.Id.ToString(),
                    fullName = $"{admin.FirstName} {admin.LastName}".Trim(),
                    Email = admin.Email ?? "",
                    phoneNumber = admin.MobileNo ?? ""
                },
                profile = new
                {
                    firstName = admin.FirstName,
                    lastName = admin.LastName ?? "",
                    gender,
                    organisationName = "",
                    address = admin.Address ?? "",
                    city = admin.City ?? "",
                    state = admin.State ?? "",
                    pincode = admin.PinCode ?? "",
                    mobileNo = admin.MobileNo ?? "",
                    photoUrl = photo,
                    standard = "", division = "", guardianName = "", guardianEmail = "", guardianMobile = "",
                    studentInstituteName = "", studentInstituteId = (int?)null
                }
            });
        }

        private async Task<IActionResult> AdminUpdateAsync(Admin admin, ProfileUpdateDto model, string? photoUrl)
        {
            string first = (model.FirstName ?? "").Trim();
            if (first.Length > 0)
            {
                if (first.Length < 2 || first.Length > 100) return BadRequest(new { success = false, message = "Please enter the first name." });
                admin.FirstName = first;
            }
            if (model.LastName != null) admin.LastName = string.IsNullOrWhiteSpace(model.LastName) ? admin.LastName : Clip(model.LastName, 100);

            if (!string.IsNullOrWhiteSpace(model.PhoneNumber))
            {
                string mobile = AdminAccountsApiController.CleanMobile(model.PhoneNumber);
                if (mobile.Length != 10) return BadRequest(new { success = false, message = "Mobile number must be 10 digits." });
                admin.MobileNo = mobile;
            }
            string? pin = Clip(model.Pincode, 10);
            if (pin != null && !pin.All(char.IsDigit)) return BadRequest(new { success = false, message = "PIN code must be digits only." });

            admin.Address = Clip(model.Address, 500) ?? admin.Address;
            admin.City = Clip(model.City, 100) ?? admin.City;
            admin.State = Clip(model.State, 100) ?? admin.State;
            admin.PinCode = pin ?? admin.PinCode;
            admin.GenderId = GenderId(model.Gender) ?? admin.GenderId;
            if (!string.IsNullOrEmpty(photoUrl)) admin.ProfileImage = photoUrl;
            admin.UpdatedOn = DateTime.Now;
            await _context.SaveChangesAsync();

            // Same person in public.users (admin made from a portal user): keep that row in step.
            string? genderLetter = admin.GenderId switch { 1 => "M", 2 => "F", 3 => "O", _ => null };
            await AdminAccountsApiController.SyncLinkedUsersRowAsync(_context, admin,
                HttpContext.RequestServices.GetRequiredService<ILogger<ProfileApiController>>(), genderLetter, photoUrl);

            // The header shows the name from the session.
            HttpContext.Session.SetString("UserFullName", $"{admin.FirstName} {admin.LastName}".Trim());
            HttpContext.Session.SetString("FirstName", admin.FirstName);
            HttpContext.Session.SetString("LastName", admin.LastName ?? "");
            HttpContext.Session.SetString("UserMobile", admin.MobileNo ?? "");

            return Ok(new { success = true, message = "Profile updated successfully!", photoUrl = admin.ProfileImage });
        }

        private static string? Clip(string? v, int max)
        {
            v = v?.Trim();
            if (string.IsNullOrEmpty(v)) return null;
            return v.Length > max ? v[..max] : v;
        }

        [HttpGet("details")]
        public async Task<IActionResult> GetProfileDetails()
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId))
                return Unauthorized(new { success = false, message = "User not authenticated." });

            var panelAdmin = await PanelAdminAsync(userId);
            if (panelAdmin != null) return await AdminDetailsAsync(panelAdmin);

            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
                return NotFound(new { success = false, message = "User not found." });

            var roles = await _userManager.GetRolesAsync(user);
            string primaryRole = roles.FirstOrDefault() ?? "User";

            var customUser = await _context.Users.FirstOrDefaultAsync(u => u.AspNetUserID == userId);
            string orgName = "";

            string standard = "";
            string division = "";
            string guardianName = "";
            string guardianEmail = "";
            string guardianMobile = "";
            string studentInstituteName = "";
            int? studentInstituteId = null;

            if (primaryRole.Equals("WJ_Affiliate", StringComparison.OrdinalIgnoreCase) || primaryRole.Equals("WJ_School", StringComparison.OrdinalIgnoreCase))
            {
                if (customUser != null)
                {
                    var institute = await _context.WJ_Institutes
                        .Where(i => i.InstituteID == customUser.UserID)
                        .FirstOrDefaultAsync();

                    orgName = primaryRole.Equals("WJ_Affiliate", StringComparison.OrdinalIgnoreCase)
                        ? (institute?.SocialOrgName ?? "")
                        : (institute?.Name ?? "");
                }
            }
            else if (primaryRole.Contains("Student", StringComparison.OrdinalIgnoreCase))
            {
                if (customUser != null)
                {
                    var studentInfo = await _context.WJ_Students
                        .Where(s => s.StudentID == customUser.UserID)
                        .Select(s => new
                        {
                            Standard = s.Standard ?? "Not Updated",
                            Division = s.Division ?? "Not Updated",
                            GardianName = s.GardianName ?? "Not Updated",
                            GuardianEmailID = s.GuardianEmailID ?? "Not Updated",
                            GuardianMobileNo = s.GuardianMobileNo ?? "Not Updated"
                        })
                        .FirstOrDefaultAsync();

                    if (studentInfo != null)
                    {
                        standard = studentInfo.Standard;
                        division = studentInfo.Division;
                        guardianName = studentInfo.GardianName;
                        guardianEmail = studentInfo.GuardianEmailID;
                        guardianMobile = studentInfo.GuardianMobileNo;
                    }

                    var studentAssociate = await _context.WJ_StudentAssociates
                        .Where(sa => sa.StudentID == customUser.UserID)
                        .FirstOrDefaultAsync();

                    if (studentAssociate != null)
                    {
                        studentInstituteId = studentAssociate.InstituteID;
                        var institute = await _context.WJ_Institutes
                            .Where(i => i.InstituteID == studentAssociate.InstituteID)
                            .FirstOrDefaultAsync();

                        studentInstituteName = institute?.Name ?? "Not Updated";
                    }
                }
            }
            else if (primaryRole.Contains("Teacher", StringComparison.OrdinalIgnoreCase))
            {
                if (customUser != null)
                {

                    var studentAssociate = await _context.WJ_TeacherAssociates
                       .Where(sa => sa.TeacherID == customUser.UserID)
                       .FirstOrDefaultAsync();

                    if (studentAssociate != null)
                    {
                        studentInstituteId = studentAssociate.InstituteID;
                        var institute = await _context.WJ_Institutes
                            .Where(i => i.InstituteID == studentAssociate.InstituteID)
                            .FirstOrDefaultAsync();

                        studentInstituteName = institute?.Name ?? "Not Updated";
                    }
                }
            }

                    // Proper Gender Mapping for UI Dropdown selection
                    string rawGender = customUser?.Gender?.Trim().ToUpper() ?? "";
            string mappedGender = "";
            if (rawGender == "M") mappedGender = "Male";
            else if (rawGender == "F") mappedGender = "Female";
            else if (rawGender == "O") mappedGender = "Other";
            else mappedGender = customUser?.Gender ?? "";

            var profileData = new
            {
                firstName = customUser?.FirstName ?? "",
                lastName = customUser?.LastName ?? "",
                gender = mappedGender,
                organisationName = orgName,
                address = customUser?.AddressLine1 ?? "",
                city = customUser?.CityName ?? "",
                state = customUser?.AddressLine3 ?? "",
                pincode = customUser?.Pincode ?? "",
                mobileNo = customUser?.MobileNo ?? user.PhoneNumber ?? "",
                photoUrl = string.IsNullOrEmpty(customUser?.PhotoUrl) ? "/uploads/profiles/default-avatar.png" : customUser.PhotoUrl,

                standard = standard,
                division = division,
                guardianName = guardianName,
                guardianEmail = customUser?.EmailID ?? "",
                guardianMobile = guardianMobile,
                studentInstituteName = studentInstituteName,
                studentInstituteId = studentInstituteId
            };

            return Ok(new
            {
                success = true,
                role = primaryRole,
                user = new
                {
                    user.Id,
                    fullName = (customUser != null ? $"{customUser.FirstName} {customUser.LastName}".Trim() : user.UserName),
                    Email = customUser?.EmailID ?? "",
                    phoneNumber = customUser?.MobileNo ?? user.PhoneNumber
                },
                profile = profileData
            });
        }

        [HttpGet("institutes")]
        public async Task<IActionResult> GetInstitutes([FromQuery] string? term)
        {
            var query = _context.WJ_Institutes.AsQueryable();

            if (!string.IsNullOrWhiteSpace(term))
            {
                query = query.Where(i => i.Name != null && i.Name.ToLower().Contains(term.ToLower()));
            }

            var list = await query
                .Select(i => new { id = i.InstituteID, text = i.Name })
                .Take(20)
                .ToListAsync();

            return Ok(list);
        }

        /// <summary>Digits-only mobile numbers, names without special characters, and so on.</summary>
        private static string? CheckProfileInput(ProfileUpdateDto m)
        {
            static bool Filled(string? v) => !string.IsNullOrWhiteSpace(v);
            if (Filled(m.FirstName) && !InputRules.IsPersonName(m.FirstName, 100)) return "First name: use letters only (no digits or special characters).";
            if (Filled(m.LastName) && !InputRules.IsPersonName(m.LastName, 100)) return "Last name: use letters only (no digits or special characters).";
            if (Filled(m.PhoneNumber) && InputRules.NormalizeMobile(m.PhoneNumber) == null) return "Please enter a valid 10-digit mobile number (digits only).";
            if (Filled(m.GuardianMobile) && InputRules.NormalizeMobile(m.GuardianMobile) == null) return "Guardian mobile: enter a valid 10-digit number (digits only).";
            if (Filled(m.GuardianName) && !InputRules.IsPersonName(m.GuardianName, 100)) return "Guardian name: use letters only (no digits or special characters).";
            if (Filled(m.GuardianEmail) && !InputRules.IsEmail(m.GuardianEmail)) return "Please enter a valid guardian email address.";
            if (Filled(m.City) && !InputRules.IsPlace(m.City, 100)) return "City: use letters only.";
            if (Filled(m.State) && !InputRules.IsPlace(m.State, 100)) return "State: use letters only.";
            if (Filled(m.Pincode) && !InputRules.IsPincode(m.Pincode)) return "PIN code must be 6 digits.";
            if (!InputRules.IsSafeText(m.Address, 500)) return "Address: the characters < and > are not allowed.";
            if (!InputRules.IsShortCode(m.Division, 20) || !InputRules.IsShortCode(m.Standard, 30)) return "Standard / division: use letters or digits only.";
            return null;
        }

        [HttpPost("update")]
        public async Task<IActionResult> UpdateProfile([FromForm] ProfileUpdateDto model)
        {
            try
            {
                var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);

                if (string.IsNullOrWhiteSpace(userId))
                {
                    return Unauthorized(new { success = false, message = "User not authenticated." });
                }

                var panelAdmin = await PanelAdminAsync(userId);
                var user = panelAdmin == null ? await _userManager.FindByIdAsync(userId) : null;

                if (user == null && panelAdmin == null)
                {
                    return NotFound(new { success = false, message = "User not found." });
                }

                var roles = user != null ? await _userManager.GetRolesAsync(user) : new List<string>();
                string primaryRole = roles.FirstOrDefault() ?? "User";

                var inputError = CheckProfileInput(model);
                if (inputError != null) return BadRequest(new { success = false, message = inputError });
                if (!string.IsNullOrWhiteSpace(model.PhoneNumber)) model.PhoneNumber = HemFoundation.Common.InputRules.NormalizeMobile(model.PhoneNumber);
                if (!string.IsNullOrWhiteSpace(model.GuardianMobile)) model.GuardianMobile = HemFoundation.Common.InputRules.NormalizeMobile(model.GuardianMobile);

                string? photoUrl = null;

                if (model.ProfilePhoto != null && model.ProfilePhoto.Length > 0)
                {
                    var photoExt = Path.GetExtension(model.ProfilePhoto.FileName).ToLowerInvariant();
                    if (!new[] { ".jpg", ".jpeg", ".png", ".webp" }.Contains(photoExt))
                        return BadRequest(new { success = false, message = "The photo must be a JPG, PNG or WEBP picture." });
                    if (model.ProfilePhoto.Length > 5 * 1024 * 1024)
                        return BadRequest(new { success = false, message = "The photo must be 5 MB or smaller." });

                    string uploadsFolder = Path.Combine(_env.WebRootPath, "uploads", "profiles", "Updates");

                    if (!Directory.Exists(uploadsFolder))
                    {
                        Directory.CreateDirectory(uploadsFolder);
                    }

                    string uniqueFileName = Guid.NewGuid().ToString("N") + photoExt;
                    string filePath = Path.Combine(uploadsFolder, uniqueFileName);

                    await using (var fileStream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        await model.ProfilePhoto.CopyToAsync(fileStream);
                    }

                    photoUrl = $"/uploads/profiles/Updates/{uniqueFileName}";
                }

                if (panelAdmin != null) return await AdminUpdateAsync(panelAdmin, model, photoUrl);
                if (user == null) return NotFound(new { success = false, message = "User not found." });

                if (!string.IsNullOrWhiteSpace(model.PhoneNumber))
                {
                    int identityRows = await _context.Set<ApplicationUser>()
                        .Where(u => u.Id == userId)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(u => u.PhoneNumber, model.PhoneNumber.Trim())
                        );

                    if (identityRows == 0)
                    {
                        return StatusCode(500, new { success = false, message = "Phone number could not be updated in AspNetUsers." });
                    }
                }

                var customUser = await _context.Users
                    .AsNoTracking()
                    .FirstOrDefaultAsync(u => u.AspNetUserID == userId);

                string? formattedGender = null;
                if (!string.IsNullOrWhiteSpace(model.Gender))
                {
                    formattedGender = model.Gender.Trim().Substring(0, 1).ToUpper();
                }

                if (customUser == null)
                {
                    var newCustomUser = new Users
                    {
                        AspNetUserID = userId,
                        EmailID = user.Email,
                        FirstName = string.IsNullOrWhiteSpace(model.FirstName) ? null : model.FirstName.Trim(),
                        LastName = string.IsNullOrWhiteSpace(model.LastName) ? null : model.LastName.Trim(),
                        Gender = primaryRole.Contains("Student", StringComparison.OrdinalIgnoreCase) ? formattedGender : null,
                        MobileNo = string.IsNullOrWhiteSpace(model.PhoneNumber) ? null : model.PhoneNumber.Trim(),
                        AddressLine1 = string.IsNullOrWhiteSpace(model.Address) ? null : model.Address.Trim(),
                        AddressLine3 = string.IsNullOrWhiteSpace(model.State) ? null : model.State.Trim(),
                        CityName = string.IsNullOrWhiteSpace(model.City) ? null : model.City.Trim(),
                        Pincode = string.IsNullOrWhiteSpace(model.Pincode) ? null : model.Pincode.Trim(),
                        PhotoUrl = photoUrl ?? "/uploads/profiles/default-avatar.png",
                        IsActive = true,
                        CreatedBy = 1,
                        CreatedDate = DateTime.UtcNow
                    };

                    _context.Users.Add(newCustomUser);
                    await _context.SaveChangesAsync();

                    if (primaryRole.Contains("Student", StringComparison.OrdinalIgnoreCase))
                    {
                        await UpsertStudentDetailsAsync(newCustomUser.UserID, model);
                    }

                    return Ok(new { success = true, message = "Profile updated successfully!", photoUrl = newCustomUser.PhotoUrl });
                }

                int affectedRows = await _context.Users
                    .Where(u => u.UserID == customUser.UserID)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(u => u.FirstName, string.IsNullOrWhiteSpace(model.FirstName) ? customUser.FirstName : model.FirstName.Trim())
                        .SetProperty(u => u.LastName, string.IsNullOrWhiteSpace(model.LastName) ? customUser.LastName : model.LastName.Trim())
                        .SetProperty(u => u.Gender, formattedGender ?? customUser.Gender)
                        .SetProperty(u => u.MobileNo, string.IsNullOrWhiteSpace(model.PhoneNumber) ? customUser.MobileNo : model.PhoneNumber.Trim())
                        .SetProperty(u => u.AddressLine1, string.IsNullOrWhiteSpace(model.Address) ? customUser.AddressLine1 : model.Address.Trim())
                        .SetProperty(u => u.AddressLine3, string.IsNullOrWhiteSpace(model.State) ? customUser.AddressLine3 : model.State.Trim())
                        .SetProperty(u => u.CityName, string.IsNullOrWhiteSpace(model.City) ? customUser.CityName : model.City.Trim())
                        .SetProperty(u => u.Pincode, string.IsNullOrWhiteSpace(model.Pincode) ? customUser.Pincode : model.Pincode.Trim())
                        .SetProperty(u => u.PhotoUrl, string.IsNullOrWhiteSpace(photoUrl) ? customUser.PhotoUrl : photoUrl)
                        .SetProperty(u => u.EmailID, string.IsNullOrWhiteSpace(model.GuardianEmail) ? model.GuardianEmail : model.GuardianEmail)
                        .SetProperty(u => u.ModifiedDate, DateTime.UtcNow)
                    );

                if (affectedRows == 0)
                {
                    return StatusCode(500, new { success = false, message = "Profile record could not be updated.", userId = customUser.UserID });
                }

                if (primaryRole.Contains("Student", StringComparison.OrdinalIgnoreCase))
                {
                    await UpsertStudentDetailsAsync(customUser.UserID, model);
                }
                if (primaryRole.Contains("Teacher", StringComparison.OrdinalIgnoreCase))
                {
                    await UpsertTeacherDetailsAsync(customUser.UserID, model);
                }

                return Ok(new
                {
                    success = true,
                    message = "Profile updated successfully!",
                    photoUrl = string.IsNullOrWhiteSpace(photoUrl) ? customUser.PhotoUrl : photoUrl
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = "Internal Server Error: " + ex.Message, details = ex.InnerException?.Message });
            }
        }

        private async Task UpsertStudentDetailsAsync(int studentId, ProfileUpdateDto model)
        {
            var studentRecord = await _context.WJ_Students
                .FirstOrDefaultAsync(s => s.StudentID == studentId);

            if (studentRecord != null)
            {
                studentRecord.Standard = string.IsNullOrWhiteSpace(model.Standard) ? studentRecord.Standard : model.Standard.Trim();
                studentRecord.Division = string.IsNullOrWhiteSpace(model.Division) ? studentRecord.Division : model.Division.Trim();
                studentRecord.GardianName = string.IsNullOrWhiteSpace(model.GuardianName) ? studentRecord.GardianName : model.GuardianName.Trim();
                studentRecord.GuardianEmailID = string.IsNullOrWhiteSpace(model.GuardianEmail) ? studentRecord.GuardianEmailID : model.GuardianEmail.Trim();
                studentRecord.GuardianMobileNo = string.IsNullOrWhiteSpace(model.GuardianMobile) ? studentRecord.GuardianMobileNo : model.GuardianMobile.Trim();

                _context.WJ_Students.Update(studentRecord);
            }
            else
            {
                var newStudent = new WJ_Students
                {
                    StudentID = studentId,
                    Standard = model.Standard?.Trim(),
                    Division = model.Division?.Trim(),
                    GardianName = model.GuardianName?.Trim(),
                    GuardianEmailID = model.GuardianEmail?.Trim(),
                    GuardianMobileNo = model.GuardianMobile?.Trim()
                };
                _context.WJ_Students.Add(newStudent);
            }

            if (model.InstituteID.HasValue && model.InstituteID.Value > 0)
            {
                var associate = await _context.WJ_StudentAssociates
                    .FirstOrDefaultAsync(sa => sa.StudentID == studentId);

                if (associate != null)
                {
                    associate.InstituteID = model.InstituteID.Value;
                    associate.IsPrimaryAssociate = true;
                    _context.WJ_StudentAssociates.Update(associate);
                }
                else
                {
                    _context.WJ_StudentAssociates.Add(new WJ_StudentAssociates
                    {
                        StudentID = studentId,
                        InstituteID = model.InstituteID.Value,
                        IsPrimaryAssociate = true
                    });
                }
            }

            await _context.SaveChangesAsync();
        }
        private async Task UpsertTeacherDetailsAsync(int teacherId, ProfileUpdateDto model)
        {
            
            

            if (model.InstituteID.HasValue && model.InstituteID.Value > 0)
            {
                var associate = await _context.WJ_TeacherAssociates
                    .FirstOrDefaultAsync(sa => sa.TeacherID == teacherId);

                if (associate != null)
                {
                    associate.InstituteID = model.InstituteID.Value;
                    associate.IsPrimaryAssociate = true;
                    _context.WJ_TeacherAssociates.Update(associate);
                }
                else
                {
                    _context.WJ_TeacherAssociates.Add(new WJ_TeacherAssociates
                    {
                        TeacherID = teacherId,
                        InstituteID = model.InstituteID.Value,
                        IsPrimaryAssociate = true
                    });
                }
            }

            await _context.SaveChangesAsync();
        }
        [HttpPost("change-password")]
        public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordDto model)
        {
            if (model == null || string.IsNullOrWhiteSpace(model.CurrentPassword) || string.IsNullOrWhiteSpace(model.NewPassword))
            {
                return BadRequest(new { success = false, message = "Current password and new password are required." });
            }

            if (model.NewPassword.Length < 6)
            {
                return BadRequest(new { success = false, message = "New password must be at least 6 characters long." });
            }

            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(userId))
            {
                return Unauthorized(new { success = false, message = "User not authenticated." });
            }

            var panelAdmin = await PanelAdminAsync(userId);
            if (panelAdmin != null)
            {
                // The admin login compares "Admins"."PlainPassword" (existing behaviour).
                if (panelAdmin.PlainPassword != model.CurrentPassword)
                    return BadRequest(new { success = false, message = "Current password is incorrect." });
                if (model.NewPassword.Length < 8 || !model.NewPassword.Any(char.IsLetter) || !model.NewPassword.Any(char.IsDigit))
                    return BadRequest(new { success = false, message = "The new password must be at least 8 characters, with letters and numbers." });

                panelAdmin.PlainPassword = model.NewPassword;
                panelAdmin.UpdatedOn = DateTime.Now;
                await _context.SaveChangesAsync();
                await AdminAccountsApiController.SyncLinkedUsersRowAsync(_context, panelAdmin,
                    HttpContext.RequestServices.GetRequiredService<ILogger<ProfileApiController>>(), newPassword: model.NewPassword);
                return Ok(new { success = true, message = "Password changed successfully! Use it from the next login." });
            }

            var user = await _context.Set<ApplicationUser>().AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null)
            {
                return NotFound(new { success = false, message = "User not found." });
            }

            var passwordHasher = new PasswordHasher<ApplicationUser>();
            var verificationResult = passwordHasher.VerifyHashedPassword(user, user.PasswordHash, model.CurrentPassword);

            if (verificationResult == PasswordVerificationResult.Failed)
            {
                return BadRequest(new { success = false, message = "Current password is incorrect." });
            }

            var newPasswordHash = passwordHasher.HashPassword(user, model.NewPassword);

            await _context.Set<ApplicationUser>()
                .Where(u => u.Id == userId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.PasswordHash, newPasswordHash));

            await _context.Users
                .Where(u => u.AspNetUserID == userId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.Password_, model.NewPassword));

            return Ok(new { success = true, message = "Password changed successfully!" });
        }
    }

    public class ProfileUpdateDto
    {
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public string? PhoneNumber { get; set; }
        public string? Address { get; set; }
        public string? City { get; set; }
        public string? State { get; set; }
        public string? Pincode { get; set; }
        public IFormFile? ProfilePhoto { get; set; }

        public string? Gender { get; set; }
        public string? Standard { get; set; }
        public string? Division { get; set; }
        public string? GuardianName { get; set; }
        public string? GuardianEmail { get; set; }
        public string? GuardianMobile { get; set; }
        public int? InstituteID { get; set; }
    }

    public class ChangePasswordDto
    {
        public string? CurrentPassword { get; set; }
        public string? NewPassword { get; set; }
    }
}