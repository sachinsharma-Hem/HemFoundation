using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace HemFoundation.Controllers
{
    public class AnbIdRequest { public int Id { get; set; } }
    public class AnbCourseDto { public int CourseId { get; set; } public string? CourseName { get; set; } }

    public class AnbSave
    {
        public int AnbId { get; set; }
        public int CourseId { get; set; }
        public string? AnbType { get; set; }
        public string? Question { get; set; }
        public string? Answer { get; set; }
        public bool IsTrue { get; set; }
        public IFormFile? SmileFile { get; set; }
        public IFormFile? SadFile { get; set; }
        public bool RemoveSmile { get; set; }
        public bool RemoveSad { get; set; }
    }

    public class AnbRowDto
    {
        public int AnbId { get; set; }
        public int? CourseId { get; set; }
        public string? CourseName { get; set; }
        public string? AnbType { get; set; }
        public string? Question { get; set; }
        public string? Answer { get; set; }
        public bool IsTrue { get; set; }
        public DateTime? EntryDate { get; set; }
        public int PlayCount { get; set; }
        public bool HasSmile { get; set; }
        public bool HasSad { get; set; }
    }

    
    [AutoValidateAntiforgeryToken]
    public class AnubhutiMasterController : Controller
    {
        private readonly IConfiguration _config;
        private readonly ILogger<AnubhutiMasterController> _logger;

        private static readonly JsonSerializerOptions CamelJson =
            new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        private static readonly string[] Types = { "Anubhuti1", "Anubhuti2", "Anubhuti3" };
        private const long MaxImageBytes = 2 * 1024 * 1024; // 2 MB per image
        private const string TrueBit = "CASE WHEN @IsTrue THEN B'1' ELSE B'0' END";

        public AnubhutiMasterController(IConfiguration config, ILogger<AnubhutiMasterController> logger)
        {
            _config = config;
            _logger = logger;
        }

        private NpgsqlConnection Db() => new(_config.GetConnectionString("DefaultConnection"));

        // Change this if your app keeps the logged-in user ID somewhere else
        private int CurrentUserId() =>
            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;

        private JsonResult Result(bool success, string message, object? data = null) =>
            Json(new { success, message, data }, CamelJson);

        // Detects the real image type from the first bytes (not from the file name)
        private static string? SniffImage(byte[] b)
        {
            if (b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "image/png";
            if (b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
            if (b.Length > 6 && b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46) return "image/gif";
            if (b.Length > 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46
                              && b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50) return "image/webp";
            return null;
        }

        private static async Task<byte[]> ReadAll(IFormFile f)
        {
            using var ms = new MemoryStream();
            await f.CopyToAsync(ms);
            return ms.ToArray();
        }

        [HttpGet]
        public IActionResult Index() => View();

        [HttpGet]
        public async Task<IActionResult> Courses()
        {
            try
            {
                await using var db = Db();
                var rows = await db.QueryAsync<AnbCourseDto>(
                    "SELECT courseid AS CourseId, coursename AS CourseName FROM courses ORDER BY coursename");
                return Result(true, "OK", rows);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load courses");
                return Result(false, "Failed to load courses.");
            }
        }

        [HttpGet]
        public async Task<IActionResult> List()
        {
            try
            {
                await using var db = Db();
                var rows = await db.QueryAsync<AnbRowDto>(@"
                    SELECT m.anbid                              AS AnbId,
                           m.courseid                           AS CourseId,
                           c.coursename                         AS CourseName,
                           m.anbtype                            AS AnbType,
                           m.anbquestion                        AS Question,
                           m.anbanswer                          AS Answer,
                           COALESCE(m.anbtrue = B'1', false)    AS IsTrue,
                           m.entrydate                          AS EntryDate,
                           (SELECT COUNT(*) FROM anubhutitransaction t WHERE t.anbid = m.anbid)::int AS PlayCount,
                           EXISTS (SELECT 1 FROM cf_anubhuti_images_upload i WHERE i.qid = m.anbid AND i.smile_image IS NOT NULL) AS HasSmile,
                           EXISTS (SELECT 1 FROM cf_anubhuti_images_upload i WHERE i.qid = m.anbid AND i.sad_image   IS NOT NULL) AS HasSad
                    FROM anubhutimaster m
                    LEFT JOIN courses c ON c.courseid = m.courseid
                    ORDER BY m.anbid DESC");
                return Result(true, "OK", rows);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load Anubhuti items");
                return Result(false, "Failed to load items.");
            }
        }

        // Serves one stored image: /AnubhutiMaster/Image?id=12&kind=smile|sad
        [HttpGet]
        public async Task<IActionResult> Image(int id, string kind)
        {
            try
            {
                var col = kind == "sad" ? "sad_image" : kind == "smile" ? "smile_image" : null;
                if (col == null) return NotFound();

                await using var db = Db();
                var bytes = await db.ExecuteScalarAsync<byte[]?>(
                    $"SELECT {col} FROM cf_anubhuti_images_upload WHERE qid = @id AND {col} IS NOT NULL ORDER BY qmid LIMIT 1",
                    new { id });
                if (bytes == null || bytes.Length == 0) return NotFound();

                Response.Headers.CacheControl = "no-cache";
                return File(bytes, SniffImage(bytes) ?? "application/octet-stream");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load image {Id}", id);
                return NotFound();
            }
        }

        [HttpPost]
        [RequestSizeLimit(10 * 1024 * 1024)]
        public async Task<IActionResult> Save([FromForm] AnbSave req)
        {
            var type = req.AnbType?.Trim();
            var question = req.Question?.Trim();
            var answer = req.Answer?.Trim();

            if (req.CourseId <= 0) return Result(false, "Please select a course.");
            if (string.IsNullOrEmpty(type) || !Types.Contains(type)) return Result(false, "Please select Anubhuti1, Anubhuti2 or Anubhuti3.");
            if (string.IsNullOrEmpty(question)) return Result(false, "Question is required.");

            // Validate images first (only Anubhuti1 uses them)
            byte[]? smile = null, sad = null;
            if (type == "Anubhuti1")
            {
                foreach (var (file, label) in new[] { (req.SmileFile, "Smile"), (req.SadFile, "Sad") })
                {
                    if (file == null || file.Length == 0) continue;
                    if (file.Length > MaxImageBytes) return Result(false, $"{label} image must be 2 MB or smaller.");
                    var bytes = await ReadAll(file);
                    if (SniffImage(bytes) == null) return Result(false, $"{label} image must be a PNG, JPG, GIF or WEBP file.");
                    if (label == "Smile") smile = bytes; else sad = bytes;
                }
            }

            try
            {
                await using var db = Db();
                await db.OpenAsync();

                if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM courses WHERE courseid = @CourseId", new { req.CourseId }) == 0)
                    return Result(false, "Selected course does not exist.");

                var dup = await db.ExecuteScalarAsync<int>(@"
                    SELECT COUNT(*) FROM anubhutimaster
                    WHERE courseid = @CourseId AND anbtype = @type
                      AND lower(btrim(anbquestion)) = lower(@question)
                      AND anbid <> @AnbId",
                    new { req.CourseId, type, question, req.AnbId });
                if (dup > 0) return Result(false, "This question already exists for the selected course and type.");

                await using var tx = await db.BeginTransactionAsync();
                int anbid;

                if (req.AnbId == 0)
                {
                    anbid = await db.ExecuteScalarAsync<int>($@"
                        INSERT INTO anubhutimaster (entrydate, courseid, anbtype, anbquestion, anbanswer, anbtrue)
                        VALUES (NOW(), @CourseId, @type, @question, @answer, {TrueBit})
                        RETURNING anbid",
                        new { req.CourseId, type, question, answer, req.IsTrue }, tx);
                }
                else
                {
                    anbid = req.AnbId;
                    var n = await db.ExecuteAsync($@"
                        UPDATE anubhutimaster
                           SET courseid = @CourseId, anbtype = @type, anbquestion = @question,
                               anbanswer = @answer, anbtrue = {TrueBit}
                         WHERE anbid = @anbid",
                        new { req.CourseId, type, question, answer, req.IsTrue, anbid }, tx);
                    if (n == 0) { await tx.RollbackAsync(); return Result(false, "Item not found."); }
                }

                if (type != "Anubhuti1")
                {
                    // Images belong to Anubhuti1 only
                    await db.ExecuteAsync("DELETE FROM cf_anubhuti_images_upload WHERE qid = @anbid", new { anbid }, tx);
                }
                else
                {
                    var existing = await db.ExecuteScalarAsync<int?>(
                        "SELECT qmid FROM cf_anubhuti_images_upload WHERE qid = @anbid ORDER BY qmid LIMIT 1", new { anbid }, tx);

                    var setSmile = smile != null || req.RemoveSmile;
                    var setSad = sad != null || req.RemoveSad;

                    if (existing != null)
                    {
                        if (setSmile || setSad)
                            await db.ExecuteAsync(@"
                                UPDATE cf_anubhuti_images_upload
                                   SET smile_image = CASE WHEN @setSmile THEN @smile ELSE smile_image END,
                                       sad_image   = CASE WHEN @setSad   THEN @sad   ELSE sad_image   END,
                                       courseid = @CourseId, entrydate = NOW(), userid = @uid
                                 WHERE qmid = @existing",
                                new { setSmile, setSad, smile, sad, req.CourseId, uid = CurrentUserId(), existing }, tx);

                        // Nothing left in the row: remove it
                        await db.ExecuteAsync(
                            "DELETE FROM cf_anubhuti_images_upload WHERE qid = @anbid AND smile_image IS NULL AND sad_image IS NULL",
                            new { anbid }, tx);
                    }
                    else if (smile != null || sad != null)
                    {
                        await db.ExecuteAsync(@"
                            INSERT INTO cf_anubhuti_images_upload (entrydate, courseid, qid, smile_image, sad_image, userid)
                            VALUES (NOW(), @CourseId, @anbid, @smile, @sad, @uid)",
                            new { req.CourseId, anbid, smile, sad, uid = CurrentUserId() }, tx);
                    }
                }

                await tx.CommitAsync();
                return Result(true, req.AnbId == 0 ? "Item added." : "Item updated.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save Anubhuti item");
                return Result(false, "Failed to save item.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> Delete([FromBody] AnbIdRequest req)
        {
            try
            {
                await using var db = Db();

                var plays = await db.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM anubhutitransaction WHERE anbid = @id", new { id = req.Id });
                if (plays > 0)
                    return Result(false, $"This item has {plays} play record(s) from students and cannot be deleted.");

                await db.OpenAsync();
                await using var tx = await db.BeginTransactionAsync();

                // Delete the master first (with the check repeated atomically), then its images
                var n = await db.ExecuteAsync(@"
                    DELETE FROM anubhutimaster m
                     WHERE m.anbid = @id
                       AND NOT EXISTS (SELECT 1 FROM anubhutitransaction t WHERE t.anbid = m.anbid)",
                    new { id = req.Id }, tx);

                if (n == 0)
                {
                    await tx.RollbackAsync();
                    return Result(false, "Item not found, or it was just played.");
                }

                await db.ExecuteAsync("DELETE FROM cf_anubhuti_images_upload WHERE qid = @id", new { id = req.Id }, tx);
                await tx.CommitAsync();
                return Result(true, "Item deleted.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete Anubhuti item {Id}", req.Id);
                return Result(false, "Failed to delete item.");
            }
        }
    }
}