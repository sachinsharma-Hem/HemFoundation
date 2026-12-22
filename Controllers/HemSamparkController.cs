using HemFoundation.Data;
using HemFoundation.Models.HemSampark;
using HemFoundation.Services.HemSampark;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace HemFoundation.Controllers
{
    public class HemSamparkController : Controller
    {
        private readonly HemSamparkAccess _access;
        private readonly ApplicationDbContext _context;
        private readonly HemSamparkPdfService _pdf;
        private readonly HemSamparkClock _clock;
        private readonly HemSamparkShare _share;

        public HemSamparkController(HemSamparkAccess access, ApplicationDbContext context,
            HemSamparkPdfService pdf, HemSamparkClock clock, HemSamparkShare share)
        {
            _access = access;
            _context = context;
            _pdf = pdf;
            _clock = clock;
            _share = share;
        }

        // Home page with the HEM Sampark login modal opened.
        private IActionResult LoginRedirect() => Redirect("/?samparkLogin=1");

        [HttpGet("HemSampark/Admin")]
        public async Task<IActionResult> Admin()
        {
            if (_access.Current == null) return LoginRedirect();

            // Logged-in non-admins go to the user dashboard.
            if (!await _access.IsAdminAsync())
                return RedirectToAction(nameof(SamparkDashboard));

            return View();
        }

        [HttpGet("HemSampark/SamparkDashboard")]
        [HttpGet("hem-sampark/dashboard")]
        public IActionResult SamparkDashboard()
        {
            if (_access.Current == null) return LoginRedirect();

            return View("~/Views/HemSampark/Dashboard.cshtml");
        }

        // =====================================================================
        // SHARED LINKS (no login): /hem-sampark/share/{id}/{token}
        // =====================================================================

        /// <summary>
        /// A publication a share link may show: the token matches, it is
        /// published with its PDF, and its date has come (a publication
        /// scheduled for a later day stays hidden until then).
        /// </summary>
        private async Task<DailySamparkEntry?> FindSharedAsync(int id, string token)
        {
            if (!_share.IsValid(id, token)) return null;
            var tomorrow = _clock.Today.AddDays(1);
            return await _context.dailysamparkentries.AsNoTracking()
                .Include(x => x.Questions)
                .FirstOrDefaultAsync(x => x.Id == id
                                          && x.Status == HemSamparkStatus.Published
                                          && x.PublishedPdfUrl != null
                                          && x.EntryDate < tomorrow);
        }

        [HttpGet("hem-sampark/share/{id:int}/{token}")]
        public async Task<IActionResult> Share(int id, string token)
        {
            string origin = $"{Request.Scheme}://{Request.Host}";
            var page = new HemSamparkSharePage
            {
                PageUrl = origin + _share.Url(id),
                LogoUrl = origin + "/images/homepage/Hem%20Sampark.png"
            };

            var entry = await FindSharedAsync(id, token);
            if (entry == null)
            {
                page.Message = _share.IsValid(id, token)
                    ? "This publication is not available right now. It may not be published yet, or it has been withdrawn."
                    : "This link is not valid. Please ask the sender for the link again.";
                Response.StatusCode = StatusCodes.Status404NotFound;
                return View("~/Views/HemSampark/Share.cshtml", page);
            }

            var master = await _context.mastersettings.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync();
            var snap = HemSamparkSnapshot.Load(entry, master);
            string v = (entry.PublishedAt?.Ticks ?? 0).ToString();
            string files = origin + _share.Url(id);

            page.Available = true;
            page.Title = snap.Title;
            page.Date = entry.EntryDate.ToString("dddd, dd MMMM yyyy", CultureInfo.InvariantCulture);
            page.IssueNumber = snap.IssueNumber;
            page.HeadingHi = snap.HeadingHi;
            page.Summary = PlainText(snap.ContentEn, 300);
            page.MorningMantra = snap.MorningMantraEn;
            page.MorningMantraHi = snap.MorningMantraHi;
            page.ValuesInFocus = snap.ValuesInFocusEn;
            page.ValuesInFocusHi = snap.ValuesInFocusHi;
            if (_pdf.ResolvePreviewImagePath(entry.PublishedPdfUrl) != null) page.ImageUrl = $"{files}/image?v={v}";
            if (_pdf.ResolvePdfPath(entry.PublishedPdfUrl) != null)
            {
                page.PdfUrl = $"{files}/pdf?v={v}";
                page.DownloadUrl = $"{files}/pdf?download=true&v={v}";
            }
            return View("~/Views/HemSampark/Share.cshtml", page);
        }

        [HttpGet("hem-sampark/share/{id:int}/{token}/image")]
        public async Task<IActionResult> ShareImage(int id, string token)
        {
            var entry = await FindSharedAsync(id, token);
            var path = entry == null ? null : _pdf.ResolvePreviewImagePath(entry.PublishedPdfUrl);
            if (path == null) return NotFound();
            Response.Headers.CacheControl = "public, max-age=600";
            return PhysicalFile(path, "image/png");
        }

        [HttpGet("hem-sampark/share/{id:int}/{token}/pdf")]
        public async Task<IActionResult> SharePdf(int id, string token, [FromQuery] bool download = false)
        {
            var entry = await FindSharedAsync(id, token);
            var path = entry == null ? null : _pdf.ResolvePdfPath(entry.PublishedPdfUrl);
            if (path == null) return NotFound();
            Response.Headers.CacheControl = "public, max-age=600";
            return download
                ? PhysicalFile(path, "application/pdf", $"HEM-Sampark-{entry!.EntryDate:yyyy-MM-dd}.pdf")
                : PhysicalFile(path, "application/pdf");
        }

        private static string PlainText(string? html, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(html)) return "";
            var text = System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", " ");
            text = System.Net.WebUtility.HtmlDecode(text);
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
            return text.Length <= maxLength ? text : text[..maxLength].TrimEnd() + "…";
        }
    }
}
