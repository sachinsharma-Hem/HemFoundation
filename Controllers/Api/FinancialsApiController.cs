using HemFoundation.Data;
using HemFoundation.Models.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PuppeteerSharp;
using PuppeteerSharp.Media;
using System.Security.Claims;
using PdfSharpCore.Pdf;
using PdfSharpCore.Pdf.IO;
using PdfSharpCore.Drawing;

namespace HemFoundation.Controllers.Api
{
    [Authorize]
    [Route("api/financials")]
    [ApiController]
    public class FinancialsApiController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly IWebHostEnvironment _env;
        private static IConfiguration? _configuration;

        public FinancialsApiController(ApplicationDbContext context, IWebHostEnvironment env, IConfiguration configuration)
        {
            _context = context;
            _env = env;
            _configuration = configuration;
        }

        private async Task<long> GetAffiliateId()
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);

            return await _context.Users
                .Where(x => x.AspNetUserID == userId)
                .Select(x => x.UserID)
                .FirstOrDefaultAsync();
        }

        [HttpGet("admin/orgs")]
        public async Task<IActionResult> GetAllOrganizations()
        {
            var list = await _context.OrganizationMasters
                .Where(o => !o.IsDeleted)
                .OrderByDescending(o => o.Id)
                .ToListAsync();
            return Ok(new { success = true, data = list });
        }

        [HttpPost("admin/save-org")]
        public async Task<IActionResult> SaveOrganization([FromForm] OrganizationDto dto)
        {
            string? logoPath = null;
            if (dto.LogoFile != null && dto.LogoFile.Length > 0)
            {
                var folder = Path.Combine(_env.WebRootPath, "uploads", "logos");
                if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);

                var fileName = Guid.NewGuid().ToString() + "_" + dto.LogoFile.FileName;
                var path = Path.Combine(folder, fileName);
                using (var fs = new FileStream(path, FileMode.Create))
                {
                    await dto.LogoFile.CopyToAsync(fs);
                }
                logoPath = "/uploads/logos/" + fileName;
            }

            if (dto.Id > 0)
            {
                var org = await _context.OrganizationMasters.FindAsync(dto.Id);
                if (org == null) return NotFound(new { success = false, message = "Organization not found" });

                org.OrgName = dto.OrgName;
                org.Address = dto.Address;
                org.IsActive = dto.IsActive;
                if (!string.IsNullOrEmpty(logoPath)) org.LogoUrl = logoPath;
                org.ModifiedDate = DateTime.UtcNow;
            }
            else
            {
                var org = new OrganizationMaster
                {
                    OrgName = dto.OrgName,
                    Address = dto.Address,
                    LogoUrl = logoPath,
                    IsActive = dto.IsActive,
                    CreatedDate = DateTime.UtcNow
                };
                _context.OrganizationMasters.Add(org);
            }

            await _context.SaveChangesAsync();
            return Ok(new { success = true, message = "Organization saved successfully." });
        }

        [HttpDelete("admin/delete-org/{id}")]
        public async Task<IActionResult> DeleteOrganization(int id)
        {
            var org = await _context.OrganizationMasters.FindAsync(id);
            if (org == null) return NotFound(new { success = false, message = "Organization not found" });

            org.IsDeleted = true;
            org.ModifiedDate = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            return Ok(new { success = true, message = "Organization deleted successfully." });
        }

        [HttpGet("admin/all-bills")]
        public async Task<IActionResult> GetAllBills([FromQuery] string? status, [FromQuery] long? affiliateId)
        {
            var query = _context.MonthlyBills.Where(b => !b.IsDeleted && b.Status != "Generated");

            if (!string.IsNullOrEmpty(status)) query = query.Where(b => b.Status == status);
            if (affiliateId.HasValue && affiliateId > 0) query = query.Where(b => b.AffiliateId == affiliateId);

            var list = await (from b in query
                              join a in _context.Users on b.AffiliateId equals a.UserID
                              join o in _context.OrganizationMasters on b.OrganizationId equals o.Id
                              join p in _context.BillPaymentDetails on b.Id equals p.MonthlyBillId into payGroup
                              from pay in payGroup.DefaultIfEmpty()
                              orderby b.CreatedDate descending
                              select new
                              {
                                  b.Id,
                                  b.BillNumber,
                                  b.BillDate,
                                  AffiliateName = a.FirstName + " " + a.LastName,
                                  OrgName = o.OrgName,
                                  b.Particulars,
                                  b.TotalAmount,
                                  b.Status,
                                  b.SignedPdfUrl,
                                  b.AdminRemarks,
                                  b.CreatedDate,
                                  Payment = pay != null ? new { pay.TransactionNumber, pay.AmountPaid } : null
                              }).ToListAsync();

            return Ok(new { success = true, data = list });
        }

        [HttpGet("admin/affiliates-list")]
        public async Task<IActionResult> GetAffiliatesList()
        {
            var affiliates = await _context.View_HF_Affiliate
                .AsNoTracking()
                .Select(x => new
                {
                    userID = x.InstituteID,
                    name = ((x.FirstName ?? "") + " " + (x.LastName ?? "")).Trim()
                })
                .Distinct()
                .OrderBy(x => x.name)
                .ToListAsync();

            return Ok(new
            {
                success = true,
                data = affiliates
            });
        }

        [HttpGet("admin/affiliate-stats/{affiliateId?}")]
        public async Task<IActionResult> GetAdminAffiliateStats(long? affiliateId)
        {
            var query = _context.MonthlyBills.Where(b => !b.IsDeleted && b.Status != "Generated");
            if (affiliateId.HasValue && affiliateId > 0) query = query.Where(b => b.AffiliateId == affiliateId);

            var stats = new
            {
                TotalBills = await query.CountAsync(),
                Approved = await query.CountAsync(b => b.Status == "Approved" || b.Status == "Paid"),
                Rejected = await query.CountAsync(b => b.Status == "Rejected"),
                PendingAmount = await query.Where(b => b.Status == "Uploaded" || b.Status == "Approved" || b.Status == "Correction Requested").SumAsync(b => (decimal?)b.TotalAmount) ?? 0,
                PaidAmount = await _context.BillPaymentDetails.Where(p => query.Select(b => b.Id).Contains(p.MonthlyBillId)).SumAsync(p => (decimal?)p.AmountPaid) ?? 0
            };
            return Ok(new { success = true, data = stats });
        }

        [HttpGet("my-stats")]
        public async Task<IActionResult> GetMyStats()
        {
            long affId = await GetAffiliateId();
            var query = _context.MonthlyBills.Where(b => b.AffiliateId == affId && !b.IsDeleted && b.Status != "Generated");

            var stats = new
            {
                TotalBills = await query.CountAsync(),
                Approved = await query.CountAsync(b => b.Status == "Approved" || b.Status == "Paid"),
                Rejected = await query.CountAsync(b => b.Status == "Rejected"),
                PendingAmount = await query.Where(b => b.Status == "Uploaded" || b.Status == "Approved" || b.Status == "Correction Requested").SumAsync(b => (decimal?)b.TotalAmount) ?? 0,
                PaidAmount = await _context.BillPaymentDetails.Where(p => query.Select(b => b.Id).Contains(p.MonthlyBillId)).SumAsync(p => (decimal?)p.AmountPaid) ?? 0
            };
            return Ok(new { success = true, data = stats });
        }

        [HttpPost("admin/process-bill")]
        public async Task<IActionResult> ProcessBillPayment([FromBody] AdminBillProcessDto dto)
        {
            var bill = await _context.MonthlyBills.FindAsync(dto.BillId);
            if (bill == null) return NotFound(new { success = false, message = "Bill not found" });

            bill.Status = dto.Status; 
            bill.AdminRemarks = dto.AdminRemarks;
            bill.ModifiedDate = DateTime.UtcNow;

            if (dto.Status == "Paid")
            {
                var pay = await _context.BillPaymentDetails.FirstOrDefaultAsync(p => p.MonthlyBillId == bill.Id);
                if (pay == null)
                {
                    pay = new BillPaymentDetail { MonthlyBillId = bill.Id };
                    _context.BillPaymentDetails.Add(pay);
                }
                pay.ApprovedBy = dto.ApprovedBy ?? "Admin";
                pay.PaymentDate = dto.PaymentDate ?? DateTime.UtcNow;
                pay.AmountPaid = dto.AmountPaid > 0 ? dto.AmountPaid : bill.TotalAmount;
                pay.TransactionNumber = dto.TransactionNumber ?? "";
                pay.PaymentBy = dto.PaymentBy ?? "Finance Team";
                pay.EntryBy = dto.EntryBy ?? User.Identity?.Name ?? "System";
                pay.CreatedDate = DateTime.UtcNow;
            }

            await _context.SaveChangesAsync();
            return Ok(new { success = true, message = "Bill status and payment details updated successfully." });
        }

        [HttpGet("init-data")]
        public async Task<IActionResult> GetInitData()
        {
            long affId = await GetAffiliateId();
            var orgs = await _context.OrganizationMasters.Where(o => o.IsActive && !o.IsDeleted).ToListAsync();
            var bankDetail = await _context.AffiliateBankDetails.FirstOrDefaultAsync(b => b.AffiliateId == affId);

            return Ok(new { success = true, organizations = orgs, bankDetail });
        }

        [HttpGet("draft-bills")]
        public async Task<IActionResult> GetDraftBills()
        {
            long affId = await GetAffiliateId();
            var draftBills = await _context.MonthlyBills
                .Where(b => b.AffiliateId == affId && b.Status == "Generated" && !b.IsDeleted)
                .OrderByDescending(b => b.CreatedDate)
                .Select(b => new
                {
                    b.Id,
                    b.BillNumber,
                    b.OrganizationId,
                    b.BillDate,
                    b.Particulars,
                    b.TotalAmount,
                    b.AmountInWords,
                    b.GeneratedPdfUrl,
                    Items = _context.MonthlyBillItems
                                .Where(i => i.MonthlyBillId == b.Id)
                                .Select(i => new { i.Description, i.Amount })
                                .ToList()
                })
                .ToListAsync();

            return Ok(new { success = true, data = draftBills });
        }

        [HttpGet("my-bills")]
        public async Task<IActionResult> GetMyBills()
        {
            long affId = await GetAffiliateId();
            var bills = await (from b in _context.MonthlyBills.Where(x => x.AffiliateId == affId && x.Status != "Generated" && !x.IsDeleted)
                               join o in _context.OrganizationMasters on b.OrganizationId equals o.Id
                               orderby b.CreatedDate descending
                               select new
                               {
                                   b.Id,
                                   b.BillNumber,
                                   b.BillDate,
                                   OrgName = o.OrgName,
                                   b.Particulars,
                                   b.TotalAmount,
                                   b.Status,
                                   b.GeneratedPdfUrl,
                                   b.SignedPdfUrl,
                                   b.AdminRemarks
                               }).ToListAsync();

            return Ok(new { success = true, data = bills });
        }

        [HttpPost("generate-monthly-bill")]
        public async Task<IActionResult> GenerateMonthlyBill(
    [FromBody] BillPayloadDto model)
        {
            try
            {
                var userId =
                    User.FindFirstValue(ClaimTypes.NameIdentifier);

                var affiliate =
                    await _context.Users
                        .FirstOrDefaultAsync(x =>
                            x.AspNetUserID == userId);

                var org =
                    await _context.OrganizationMasters
                        .FindAsync(model.OrganizationId);

                if (affiliate == null || org == null)
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "Invalid Affiliate/User or Organization"
                    });
                }

                long affId = affiliate.UserID;

                var bankDetail =
                    await _context.AffiliateBankDetails
                        .FirstOrDefaultAsync(
                            b => b.AffiliateId == affId);

                if (bankDetail == null)
                {
                    bankDetail =
                        new AffiliateBankDetail
                        {
                            AffiliateId = affId
                        };

                    _context.AffiliateBankDetails.Add(bankDetail);
                }

                bankDetail.AccountName = model.AccountName;
                bankDetail.AccountNumber = model.AccountNumber;
                bankDetail.BankName = model.BankName;
                bankDetail.IFSC = model.IFSC;
                bankDetail.PAN = model.PAN;

                MonthlyBill bill;

                if (model.BillId.HasValue &&
                    model.BillId > 0)
                {
                    bill =
                        await _context.MonthlyBills
                            .FindAsync(model.BillId.Value);

                    if (bill == null ||
                        bill.Status != "Generated")
                    {
                        return BadRequest(new
                        {
                            success = false,
                            message = "Cannot edit this bill."
                        });
                    }

                    bill.OrganizationId =
                        model.OrganizationId;

                    bill.BillDate =
                        model.BillDate;

                    bill.Particulars =
                        model.Particulars;

                    bill.TotalAmount =
                        model.TotalAmount;

                    bill.AmountInWords =
                        model.AmountInWords;

                    bill.ModifiedDate =
                        DateTime.UtcNow;

                    var oldItems =
                        _context.MonthlyBillItems
                            .Where(i =>
                                i.MonthlyBillId == bill.Id);

                    _context.MonthlyBillItems
                        .RemoveRange(oldItems);
                }
                else
                {
                    var lastBill =
                        await _context.MonthlyBills
                            .OrderByDescending(b => b.Id)
                            .FirstOrDefaultAsync();

                    int nextNumber =
                        lastBill != null &&
                        int.TryParse(
                            lastBill.BillNumber,
                            out var parsedNum)
                            ? parsedNum + 1
                            : 1;

                    bill =
                        new MonthlyBill
                        {
                            AffiliateId = affId,

                            BillNumber =
                                nextNumber.ToString("D4"),

                            OrganizationId =
                                model.OrganizationId,

                            BillDate =
                                model.BillDate,

                            Particulars =
                                model.Particulars,

                            TotalAmount =
                                model.TotalAmount,

                            AmountInWords =
                                model.AmountInWords,

                            Status = "Generated",

                            CreatedDate =
                                DateTime.UtcNow
                        };

                    _context.MonthlyBills.Add(bill);
                }

                await _context.SaveChangesAsync();

                foreach (var item in model.Items)
                {
                    _context.MonthlyBillItems.Add(
                        new MonthlyBillItem
                        {
                            MonthlyBillId = bill.Id,
                            Description = item.Description,
                            Amount = item.Amount
                        });
                }

                await _context.SaveChangesAsync();

                // =====================================================
                // PDF GENERATION
                // =====================================================

                string pdfUrl =
                    await GeneratePdfAsync(
                        bill,
                        affiliate,
                        org,
                        bankDetail,
                        model.Items
                    );

                bill.GeneratedPdfUrl =
                    pdfUrl;

                await _context.SaveChangesAsync();

                // Notify the admin team (once per bill; editing the same bill again does not repeat it)
                string affName = HemFoundation.Services.Notifications.AdminAlerts.Name(affiliate.FirstName, affiliate.LastName, "Affiliate " + affId);
                await HemFoundation.Services.Notifications.AdminAlerts.SendAsync(HttpContext, "affiliate_bill",
                    $"affiliate-bill:{bill.Id}:generated",
                    $"Monthly bill added by {affName}",
                    $"{affName} added monthly bill #{bill.BillNumber} for {HemFoundation.Services.Notifications.AdminAlerts.Money(bill.TotalAmount)} (bill date {bill.BillDate:dd MMM yyyy}, billed to {org.OrgName}). Submitted on {HemFoundation.Services.Notifications.NotificationService.NowIst():dd MMM yyyy, hh:mm tt}.",
                    $"/admin/ManageBillings?tab=bills&bill={bill.Id}", affId, affName);

                return Ok(new
                {
                    success = true,
                    pdfUrl = pdfUrl,
                    billId = bill.Id
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    "GENERATE MONTHLY BILL ERROR:"
                );

                Console.WriteLine(
                    ex.ToString()
                );

                return StatusCode(500, new
                {
                    success = false,
                    message = ex.Message,
                    innerMessage =
                        ex.InnerException?.Message
                });
            }
        }


        [HttpPost("upload-signed-bill")]
        public async Task<IActionResult> UploadSignedBill([FromForm] int billId, [FromForm] IFormFile signedFile)
        {
            var bill = await _context.MonthlyBills.FindAsync(billId);
            if (bill == null)
                return NotFound(new { success = false, message = "Bill not found" });

            if (signedFile == null || signedFile.Length == 0)
            {
                return BadRequest(new { success = false, message = "Please select a valid PDF file." });
            }

            try
            {
                var uploadUrl = _configuration["FileSettings:InHouseUploadUrl"];
                var apiKey = _configuration["FileSettings:ApiKey"];

                if (string.IsNullOrEmpty(uploadUrl))
                {
                    return StatusCode(500, new { success = false, message = "InHouseUploadUrl configuration is missing." });
                }

                using var httpClient = new HttpClient();
                using var formData = new MultipartFormDataContent();

                using var stream = signedFile.OpenReadStream();
                using var streamContent = new StreamContent(stream);

                formData.Add(streamContent, "file", signedFile.FileName);

                if (!string.IsNullOrEmpty(apiKey))
                {
                    httpClient.DefaultRequestHeaders.Add("X-API-Key", apiKey);
                }

                var response = await httpClient.PostAsync(uploadUrl, formData);

                if (!response.IsSuccessStatusCode)
                {
                    var errorResponse = await response.Content.ReadAsStringAsync();
                    return StatusCode(500, new { success = false, message = "Failed to upload file to central server.", details = errorResponse });
                }

                var resultJson = await response.Content.ReadAsStringAsync();

                using var doc = System.Text.Json.JsonDocument.Parse(resultJson);
                var root = doc.RootElement;

                string savedPath = string.Empty;
                if (root.TryGetProperty("filePath", out var pathProp))
                {
                    savedPath = pathProp.GetString();
                }
                else if (root.TryGetProperty("url", out var urlProp))
                {
                    savedPath = urlProp.GetString();
                }
                else
                {
                    savedPath = "/uploads/signed_bills/" + signedFile.FileName;
                }

                bill.SignedPdfUrl = savedPath;
                bill.Status = "Uploaded";
                bill.ModifiedDate = DateTime.UtcNow;
                await _context.SaveChangesAsync();

                var billAff = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserID == bill.AffiliateId);
                string billAffName = HemFoundation.Services.Notifications.AdminAlerts.Name(billAff?.FirstName, billAff?.LastName, "Affiliate " + bill.AffiliateId);
                await HemFoundation.Services.Notifications.AdminAlerts.SendAsync(HttpContext, "affiliate_bill",
                    $"affiliate-bill:{bill.Id}:signed:{bill.ModifiedDate:yyyyMMddHHmmss}",
                    $"Signed monthly bill submitted by {billAffName}",
                    $"{billAffName} submitted the signed monthly bill #{bill.BillNumber} for {HemFoundation.Services.Notifications.AdminAlerts.Money(bill.TotalAmount)} (bill date {bill.BillDate:dd MMM yyyy}) on {HemFoundation.Services.Notifications.NotificationService.NowIst():dd MMM yyyy, hh:mm tt}. It is ready for approval.",
                    $"/admin/ManageBillings?tab=bills&bill={bill.Id}", bill.AffiliateId, billAffName);

                return Ok(new { success = true, message = "Signed bill uploaded successfully!" });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = "An error occurred while uploading the file.", error = ex.Message });
            }
        }

        private async Task<string> GeneratePdfAsync(
           MonthlyBill bill,
           Users aff,
           OrganizationMaster org,
           AffiliateBankDetail bank,
           List<BillItemDto> items)
        {
            try
            {
                string itemRows = "";

                if (items != null && items.Count > 0)
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        string description = items[i].Description ?? "";
                        decimal amount = items[i].Amount;

                        itemRows += $@"
                    <tr style='border-bottom: 1px solid #e0e0e0;'>
                        <td style='padding: 12px 15px; text-align: center; color: #555;'>
                            {i + 1}
                        </td>

                        <td style='padding: 12px 15px; color: #333;'>
                            {System.Net.WebUtility.HtmlEncode(description)}
                        </td>

                        <td style='padding: 12px 15px; text-align: right; color: #333; font-weight: 500;'>
                            ₹{amount:0.00}
                        </td>
                    </tr>";
                    }
                }
                else
                {
                    itemRows = @"
                <tr>
                    <td colspan='3'
                        style='padding: 20px; text-align: center; color: #777;'>
                        No items available
                    </td>
                </tr>";
                }

                string orgName = org?.OrgName ?? "Organization";
                string orgAddress = org?.Address ?? "";

                string firstName = aff?.FirstName ?? "";
                string lastName = aff?.LastName ?? "";

                string affiliateName =
                    $"{firstName} {lastName}".Trim();

                if (string.IsNullOrWhiteSpace(affiliateName))
                {
                    affiliateName = "Affiliate";
                }

                string affiliateAddress =
                    string.IsNullOrWhiteSpace(aff?.AddressLine1)
                        ? "Address not available"
                        : aff.AddressLine1;

                string mobile =
                    string.IsNullOrWhiteSpace(aff?.MobileNo)
                        ? "N/A"
                        : aff.MobileNo;

                string email =
                    string.IsNullOrWhiteSpace(aff?.EmailID)
                        ? "N/A"
                        : aff.EmailID;

                string accountName =
                    bank?.AccountName ?? "N/A";

                string accountNumber =
                    bank?.AccountNumber ?? "N/A";

                string bankName =
                    bank?.BankName ?? "N/A";

                string ifsc =
                    bank?.IFSC ?? "N/A";

                string pan =
                    bank?.PAN ?? "N/A";

                string particulars =
                    bill?.Particulars ?? "";

                string amountInWords =
                    bill?.AmountInWords ?? "Zero";

                string billNumber =
                    bill?.BillNumber ?? "N/A";

                string base64Logo = "";

                if (org != null && !string.IsNullOrWhiteSpace(org.LogoUrl))
                {
                    try
                    {
                        string relativeLogoPath =
                            org.LogoUrl.TrimStart('/')
                                    .Replace("/", Path.DirectorySeparatorChar.ToString());

                        string physicalPath =
                            Path.Combine(
                                _env.WebRootPath,
                                relativeLogoPath
                            );

                        if (System.IO.File.Exists(physicalPath))
                        {
                            byte[] imageArray =
                                await System.IO.File.ReadAllBytesAsync(physicalPath);

                            string ext =
                                Path.GetExtension(physicalPath)
                                    .Replace(".", "")
                                    .ToLowerInvariant();

                            if (string.IsNullOrWhiteSpace(ext))
                            {
                                ext = "png";
                            }

                            base64Logo =
                                $"data:image/{ext};base64,{Convert.ToBase64String(imageArray)}";
                        }
                    }
                    catch
                    {
                        base64Logo = "";
                    }
                }

                string logoHtml;

                if (!string.IsNullOrEmpty(base64Logo))
                {
                    logoHtml = $@"
                <img
                    src='{base64Logo}'
                    style='
                        max-height: 80px;
                        max-width: 250px;
                        object-fit: contain;
                    '
                />";
                }
                else
                {
                    logoHtml = $@"
                <h2 style='
                    color:#0b5ed7;
                    margin:0;
                '>
                    {System.Net.WebUtility.HtmlEncode(orgName)}
                </h2>";
                }

                string htmlContent = $@"
<!DOCTYPE html>
<html>
<head>
    <meta charset='UTF-8' />
    <style>
        * {{ box-sizing: border-box; }}
        body {{
            font-family: ""Helvetica Neue"", Helvetica, Arial, sans-serif;
            padding: 50px;
            background-color: #fff;
            color: #333;
            margin: 0;
        }}
        table {{ border-collapse: collapse; }}
    </style>
</head>
<body>
    <table width='100%' style='border-bottom: 3px solid #0b5ed7; padding-bottom: 20px; margin-bottom: 30px;'>
        <tr>
            <td width='60%' valign='top'>{logoHtml}</td>
            <td width='40%' valign='top' style='text-align: right;'>
                <h1 style='color: #0b5ed7; margin: 0 0 5px 0; font-size: 32px; letter-spacing: 2px;'>INVOICE</h1>
                <p style='margin: 0; font-size: 14px; color: #777;'>
                    <b>Bill No:</b> {System.Net.WebUtility.HtmlEncode(billNumber)}<br>
                    <b>Date:</b> {bill.BillDate:dd-MMM-yyyy}
                </p>
            </td>
        </tr>
    </table>

    <table width='100%' style='margin-bottom: 40px;'>
        <tr>
            <td width='50%' valign='top' style='padding-right: 20px;'>
                <h4 style='margin: 0 0 10px 0; color: #fff; background-color: #6c757d; padding: 6px 12px; display: inline-block; border-radius: 4px; font-size: 12px; text-transform: uppercase;'>Billed To</h4>
                <p style='margin: 0; font-size: 15px; line-height: 1.6;'>
                    <strong style='font-size: 18px; color: #212529;'>{System.Net.WebUtility.HtmlEncode(orgName)}</strong><br>
                    {System.Net.WebUtility.HtmlEncode(orgAddress).Replace("\r\n", "<br>").Replace("\n", "<br>")}
                </p>
            </td>
            <td width='50%' valign='top' style='text-align: right; padding-left: 20px;'>
                <h4 style='margin: 0 0 10px 0; color: #fff; background-color: #198754; padding: 6px 12px; display: inline-block; border-radius: 4px; font-size: 12px; text-transform: uppercase;'>From</h4>
                <p style='margin: 0; font-size: 15px; line-height: 1.6;'>
                    <strong style='font-size: 18px; color: #212529;'>{System.Net.WebUtility.HtmlEncode(affiliateName)}</strong><br>
                    {System.Net.WebUtility.HtmlEncode(affiliateAddress)}<br>
                    <b>Phone:</b> {System.Net.WebUtility.HtmlEncode(mobile)}<br>
                    <b>Email:</b> {System.Net.WebUtility.HtmlEncode(email)}
                </p>
            </td>
        </tr>
    </table>

    <div style='background-color: #f8f9fa; padding: 10px 15px; border-left: 4px solid #0b5ed7; margin-bottom: 25px;'>
        <h5 style='margin: 0; font-size: 14px; color: #555;'>PARTICULARS</h5>
        <p style='margin: 5px 0 0 0; font-size: 16px; font-weight: bold; color: #000;'>{System.Net.WebUtility.HtmlEncode(particulars)}</p>
    </div>

    <table width='100%' style='border-collapse: collapse; margin-bottom: 30px; font-size: 15px;'>
        <thead>
            <tr style='background-color: #0b5ed7; color: #fff;'>
                <th style='padding: 12px 15px; text-align: center; width: 10%; border-radius: 6px 0 0 0;'>S.No</th>
                <th style='padding: 12px 15px; text-align: left; width: 65%;'>Description (Annexure)</th>
                <th style='padding: 12px 15px; text-align: right; width: 25%; border-radius: 0 6px 0 0;'>Amount (Rs)</th>
            </tr>
        </thead>
        <tbody>
            {itemRows}
        </tbody>
        <tfoot>
            <tr>
                <td colspan='2' style='padding: 15px; text-align: right; font-size: 16px; border-top: 2px solid #0b5ed7;'>
                    <b>Total Amount:</b>
                </td>
                <td style='padding: 15px; text-align: right; font-size: 18px; color: #198754; border-top: 2px solid #0b5ed7;'>
                    <b>₹{bill.TotalAmount:0.00}</b>
                </td>
            </tr>
        </tfoot>
    </table>

    <p style='font-size: 14px; background-color: #e9ecef; padding: 10px; border-radius: 4px;'>
        <b>Amount in Words:</b> Rupees {System.Net.WebUtility.HtmlEncode(amountInWords)} Only.
    </p>

    <table width='100%' style='margin-top: 50px;'>
        <tr>
            <td width='60%' valign='bottom'>
                <div style='border: 1px solid #dee2e6; border-radius: 6px; padding: 15px; background-color: #fcfcfc;'>
                    <h4 style='margin: 0 0 10px 0; color: #495057; font-size: 14px; text-transform: uppercase;'>Bank Details for Payment</h4>
                    <table style='font-size: 13px; color: #555;' cellpadding='3'>
                        <tr><td><b>Account Name:</b></td><td>{System.Net.WebUtility.HtmlEncode(accountName)}</td></tr>
                        <tr><td><b>Account No:</b></td><td>{System.Net.WebUtility.HtmlEncode(accountNumber)}</td></tr>
                        <tr><td><b>Bank Name:</b></td><td>{System.Net.WebUtility.HtmlEncode(bankName)}</td></tr>
                        <tr><td><b>IFSC Code:</b></td><td>{System.Net.WebUtility.HtmlEncode(ifsc)}</td></tr>
                        <tr><td><b>PAN No:</b></td><td>{System.Net.WebUtility.HtmlEncode(pan)}</td></tr>
                    </table>
                </div>
            </td>
            <td width='40%' valign='bottom' style='text-align: center; padding-left: 30px;'>
                <div style='border-bottom: 1px solid #000; width: 100%; height: 40px; margin-bottom: 5px;'></div>
                <b style='font-size: 14px; color: #333;'>Signature of Affiliate</b>
            </td>
        </tr>
    </table>
</body>
</html>";

                string tempDir = Path.Combine(_env.WebRootPath, "uploads", "temp");
                if (!Directory.Exists(tempDir))
                {
                    Directory.CreateDirectory(tempDir);
                }

                string fileName = $"Bill_{billNumber}_{DateTime.Now.Ticks}.pdf";
                string tempFilePath = Path.Combine(tempDir, fileName);

                string chromiumPath = Path.Combine(_env.ContentRootPath, "Chromium");
                if (!Directory.Exists(chromiumPath))
                {
                    throw new Exception("Chromium directory not found: " + chromiumPath);
                }

                var browserFetcher =
                    new PuppeteerSharp.BrowserFetcher(
                        new PuppeteerSharp.BrowserFetcherOptions
                        {
                            Path = chromiumPath
                        });

                var installedBrowser =
                    await browserFetcher.DownloadAsync();

                string executablePath =
                    installedBrowser.GetExecutablePath();

                if (string.IsNullOrWhiteSpace(executablePath) || !System.IO.File.Exists(executablePath))
                {
                    throw new Exception("Chromium executable path is invalid.");
                }

                using var browser =
                    await Puppeteer.LaunchAsync(
                        new LaunchOptions
                        {
                            Headless = true,
                            ExecutablePath = executablePath,
                            Args = new[]
                            {
                                "--no-sandbox",
                                "--disable-setuid-sandbox",
                                "--disable-dev-shm-usage",
                                "--disable-gpu",
                                "--disable-software-rasterizer",
                                "--no-first-run",
                                "--no-zygote"
                            },
                            Timeout = 120000
                        }
                    );

                using var page = await browser.NewPageAsync();

                await page.SetContentAsync(
                    htmlContent,
                    new NavigationOptions
                    {
                        WaitUntil = new[] { WaitUntilNavigation.Load },
                        Timeout = 120000
                    }
                );

                await page.PdfAsync(
                    tempFilePath,
                    new PdfOptions
                    {
                        Format = PaperFormat.A4,
                        PrintBackground = true,
                        MarginOptions = new MarginOptions
                        {
                            Top = "10px",
                            Bottom = "10px",
                            Left = "10px",
                            Right = "10px"
                        }
                    }
                );

                if (!System.IO.File.Exists(tempFilePath))
                {
                    throw new Exception("PDF generation completed but file was not found.");
                }

                var fileInfo = new System.IO.FileInfo(tempFilePath);
                if (fileInfo.Length == 0)
                {
                    throw new Exception("Generated PDF file is empty.");
                }

                // =========================================================
                // UPLOAD TO CENTRAL SERVER (InHouseUploadUrl)
                // =========================================================
                var uploadUrl = _configuration["FileSettings:InHouseUploadUrl"];
                var apiKey = _configuration["FileSettings:ApiKey"];

                if (string.IsNullOrEmpty(uploadUrl))
                {
                    throw new Exception("InHouseUploadUrl configuration is missing.");
                }

                using var httpClient = new HttpClient();
                using var formData = new MultipartFormDataContent();

                byte[] pdfBytes = await System.IO.File.ReadAllBytesAsync(tempFilePath);
                using var byteContent = new ByteArrayContent(pdfBytes);
                byteContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
                formData.Add(byteContent, "file", fileName);

                if (!string.IsNullOrEmpty(apiKey))
                {
                    httpClient.DefaultRequestHeaders.Add("X-API-Key", apiKey);
                }

                var response = await httpClient.PostAsync(uploadUrl, formData);

                // Local temp file delete karein
                if (System.IO.File.Exists(tempFilePath))
                {
                    System.IO.File.Delete(tempFilePath);
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new Exception("Failed to upload generated PDF to central server.");
                }

                var resultJson = await response.Content.ReadAsStringAsync();
                using var doc = System.Text.Json.JsonDocument.Parse(resultJson);
                var root = doc.RootElement;

                string remotePdfUrl = string.Empty;
                if (root.TryGetProperty("filePath", out var pathProp))
                {
                    remotePdfUrl = pathProp.GetString();
                }
                else if (root.TryGetProperty("url", out var urlProp))
                {
                    remotePdfUrl = urlProp.GetString();
                }
                else
                {
                    remotePdfUrl = "/uploads/bills/" + fileName;
                }

                return remotePdfUrl;
            }
            catch (Exception)
            {
                throw;
            }
        }

        [HttpGet("admin/expense-bills")]
        public async Task<IActionResult> GetAdminExpenseBills([FromQuery] long? affiliateId, [FromQuery] string? month)
        {
            var query = _context.MonthlyExpenseBills.Where(x => !x.IsDeleted);

            if (affiliateId.HasValue && affiliateId > 0)
                query = query.Where(x => x.AffiliateId == affiliateId.Value);

            if (!string.IsNullOrEmpty(month))
                query = query.Where(x => x.MonthYear.Contains(month));

            var list = await (from b in query
                              join u in _context.Users on b.AffiliateId equals u.UserID
                              orderby b.CreatedDate descending
                              select new
                              {
                                  b.Id,
                                  b.MonthYear,
                                  b.TotalAmount,
                                  b.Status,
                                  b.GeneratedPdfUrl,
                                  b.SignedPdfUrl,
                                  b.AdminRemarks,
                                  AffiliateName = (u.FirstName ?? "") + " " + (u.LastName ?? "")
                              }).ToListAsync();

            return Ok(new { success = true, data = list });
        }

        [HttpPost("admin/process-expense-bill")]
        public async Task<IActionResult> ProcessAdminExpenseBill([FromBody] ExpenseProcessDto dto)
        {
            var bill = await _context.MonthlyExpenseBills.FindAsync(dto.BillId);
            if (bill == null) return NotFound(new { success = false, message = "Bill not found" });

            bill.Status = dto.Status; 
            bill.AdminRemarks = dto.AdminRemarks;
            bill.ModifiedDate = DateTime.UtcNow;

            await _context.SaveChangesAsync();
            return Ok(new { success = true, message = "Monthly expense bill status updated successfully." });
        }

      
        [HttpGet("admin/affiliate-monthly-expenses")]
        public async Task<IActionResult> GetAffiliateMonthlyExpenses([FromQuery] long billId)
        {
            try
            {
                var bill = await _context.MonthlyExpenseBills
                    .FirstOrDefaultAsync(x => x.Id == billId && !x.IsDeleted);

                if (bill == null)
                {
                    return NotFound(new { success = false, message = "Bill not found." });
                }

                if (!DateTime.TryParseExact(bill.MonthYear, "MMMM-yyyy", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime targetMonth))
                {
                    return BadRequest(new { success = false, message = "Invalid month format." });
                }

                int year = targetMonth.Year;
                int month = targetMonth.Month;

                var expenses = await _context.AffiliateExpenses
                    .Where(x => x.AffiliateId == bill.AffiliateId && !x.IsDeleted &&
                                x.ExpenseDate.Year == year && x.ExpenseDate.Month == month)
                    .OrderBy(x => x.ExpenseDate)
                    .ToListAsync();

                return Ok(new { success = true, data = new { bill, expenses } });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }

        private string GetCentralFileUrl(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return string.Empty;

            if (Uri.TryCreate(filePath, UriKind.Absolute, out _))
                return filePath;

            string baseUrl = _configuration["FileSettings:BaseUrl"] ?? string.Empty;
            return $"{baseUrl.TrimEnd('/')}/{filePath.TrimStart('/')}";
        }
        [HttpGet("admin/download-merged-expense-pdf")]
        public async Task<IActionResult> DownloadMergedExpensePdf([FromQuery] long billId)
        {
            try
            {
                var bill = await _context.MonthlyExpenseBills
                    .FirstOrDefaultAsync(x => x.Id == billId && !x.IsDeleted);

                if (bill == null)
                {
                    return NotFound(new { success = false, message = "Bill not found." });
                }

                var affiliate = await _context.Users.FirstOrDefaultAsync(x => x.UserID == bill.AffiliateId);
                string affiliateName = affiliate != null ? $"{affiliate.FirstName}_{affiliate.LastName}".Trim() : "Affiliate";
                affiliateName = System.Text.RegularExpressions.Regex.Replace(affiliateName, @"[^\w\s_-]", "").Replace(" ", "_");

                string primaryPdfRelativePath = !string.IsNullOrEmpty(bill.SignedPdfUrl) ? bill.SignedPdfUrl : bill.GeneratedPdfUrl;

                if (string.IsNullOrEmpty(primaryPdfRelativePath))
                {
                    return NotFound(new { success = false, message = "No bill PDF found for merging." });
                }

                if (!DateTime.TryParseExact(bill.MonthYear, "MMMM-yyyy", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime targetMonth))
                {
                    return BadRequest(new { success = false, message = "Invalid month format." });
                }

                var expenses = await _context.AffiliateExpenses
                    .Where(x => x.AffiliateId == bill.AffiliateId && !x.IsDeleted &&
                                x.ExpenseDate.Year == targetMonth.Year && x.ExpenseDate.Month == targetMonth.Month)
                    .ToListAsync();

                using var outputDocument = new PdfSharpCore.Pdf.PdfDocument();
                using var httpClient = new HttpClient();

                string primaryPdfUrl = GetCentralFileUrl(primaryPdfRelativePath);
                if (!string.IsNullOrEmpty(primaryPdfUrl))
                {
                    try
                    {
                        byte[] primaryBytes = await httpClient.GetByteArrayAsync(primaryPdfUrl);
                        using var primaryStream = new MemoryStream(primaryBytes);
                        using var inputDocument = PdfSharpCore.Pdf.IO.PdfReader.Open(primaryStream, PdfSharpCore.Pdf.IO.PdfDocumentOpenMode.Import);
                        foreach (var page in inputDocument.Pages)
                        {
                            outputDocument.AddPage(page);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Failed to load primary PDF from URL {primaryPdfUrl}: {ex.Message}");
                    }
                }

                foreach (var exp in expenses)
                {
                    if (!string.IsNullOrEmpty(exp.ReceiptPath))
                    {
                        string receiptUrl = GetCentralFileUrl(exp.ReceiptPath);
                        if (!string.IsNullOrEmpty(receiptUrl))
                        {
                            try
                            {
                                byte[] fileBytes = await httpClient.GetByteArrayAsync(receiptUrl);
                                string ext = Path.GetExtension(exp.ReceiptPath).ToLower();

                                if (ext == ".pdf")
                                {
                                    using var receiptStream = new MemoryStream(fileBytes);
                                    using var receiptPdf = PdfSharpCore.Pdf.IO.PdfReader.Open(receiptStream, PdfSharpCore.Pdf.IO.PdfDocumentOpenMode.Import);
                                    foreach (var page in receiptPdf.Pages)
                                    {
                                        outputDocument.AddPage(page);
                                    }
                                }
                                else if (ext == ".jpg" || ext == ".jpeg" || ext == ".png" || ext == ".webp")
                                {
                                    var page = outputDocument.AddPage();
                                    using var gfx = PdfSharpCore.Drawing.XGraphics.FromPdfPage(page);
                                    using var imageStream = new MemoryStream(fileBytes);
                                    using var image = PdfSharpCore.Drawing.XImage.FromStream(() => imageStream);

                                    double width = page.Width.Point - 40;
                                    double height = (image.PixelHeight * width) / image.PixelWidth;
                                    double maxHeight = page.Height.Point - 40;

                                    if (height > maxHeight)
                                    {
                                        height = maxHeight;
                                        width = (image.PixelWidth * height) / image.PixelHeight;
                                    }

                                    gfx.DrawImage(image, 20, 20, width, height);
                                }
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"Failed to load receipt from URL {receiptUrl}: {ex.Message}");
                            }
                        }
                    }
                }

                using var finalStream = new MemoryStream();
                outputDocument.Save(finalStream, false);
                byte[] bytes = finalStream.ToArray();
                string currentTimestamp = DateTime.Now.ToString("dd-MM-yyyy_HH-mm-ss");
                string downloadableFileName = $"{affiliateName}_{bill.MonthYear}_{currentTimestamp}.pdf";

                Response.Headers.Add("Content-Disposition", $"attachment; filename=\"{downloadableFileName}\"");

                return File(bytes, "application/pdf", downloadableFileName);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = ex.Message });
            }
        }
    }

    public class OrganizationDto
    {
        public int Id { get; set; }
        public string OrgName { get; set; } = string.Empty;
        public string Address { get; set; } = string.Empty;
        public bool IsActive { get; set; } = true;
        public IFormFile? LogoFile { get; set; }
    }

    public class AdminBillProcessDto
    {
        public int BillId { get; set; }
        public string Status { get; set; } = string.Empty; 
        public string? AdminRemarks { get; set; }
        public string? ApprovedBy { get; set; }
        public DateTime? PaymentDate { get; set; }
        public decimal AmountPaid { get; set; }
        public string? TransactionNumber { get; set; }
        public string? PaymentBy { get; set; }
        public string? EntryBy { get; set; }
    }

    public class BillPayloadDto
    {
        public int? BillId { get; set; } 
        public int OrganizationId { get; set; }
        public DateTime BillDate { get; set; }
        public string Particulars { get; set; } = string.Empty;
        public decimal TotalAmount { get; set; }
        public string AmountInWords { get; set; } = string.Empty;
        public string AccountName { get; set; } = string.Empty;
        public string AccountNumber { get; set; } = string.Empty;
        public string BankName { get; set; } = string.Empty;
        public string IFSC { get; set; } = string.Empty;
        public string PAN { get; set; } = string.Empty;
        public List<BillItemDto> Items { get; set; } = new List<BillItemDto>();
    }

    public class BillItemDto
    {
        public string Description { get; set; } = string.Empty;
        public decimal Amount { get; set; }
    }

    public class ExpenseProcessDto
    {
        public long BillId { get; set; }
        public string Status { get; set; } = string.Empty;
        public string? AdminRemarks { get; set; }
    }
}