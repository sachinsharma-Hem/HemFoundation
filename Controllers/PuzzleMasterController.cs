using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace HemFoundation.Controllers
{
    public class PuzzleIdRequest { public int Id { get; set; } }

    public class PuzzleSaveRequest
    {
        public int PuzzleId { get; set; }
        public int CourseId { get; set; }
        public string? Size { get; set; }
        public string? Difficulty { get; set; }
        public string? Answer { get; set; }
        public bool IsActive { get; set; } = true;
    }

    public class PuzzleDto
    {
        public int PuzzleId { get; set; }
        public int? CourseId { get; set; }
        public string? CourseName { get; set; }
        public string? Size { get; set; }
        public string? Difficulty { get; set; }
        public string? Answer { get; set; }
        public bool IsActive { get; set; }
        public DateTime? EntryDate { get; set; }
    }

    public class PuzzleCourseDto { public int CourseId { get; set; } public string? CourseName { get; set; } }

   
    [AutoValidateAntiforgeryToken]
    public class PuzzleMasterController : Controller
    {
        private readonly IConfiguration _config;
        private readonly ILogger<PuzzleMasterController> _logger;

        private static readonly JsonSerializerOptions CamelJson =
            new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        private const string ActiveBit = "CASE WHEN @IsActive THEN B'1' ELSE B'0' END";
        private const string NotDeleted = "COALESCE(isdeleted, B'0') = B'0'";

        public PuzzleMasterController(IConfiguration config, ILogger<PuzzleMasterController> logger)
        {
            _config = config;
            _logger = logger;
        }

        private NpgsqlConnection Db() => new(_config.GetConnectionString("DefaultConnection"));

        // Change this if your app keeps the logged-in user ID somewhere else (e.g. session)
        private int CurrentUserId() =>
            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;

        private JsonResult Result(bool success, string message, object? data = null) =>
            Json(new { success, message, data }, CamelJson);

        [HttpGet]
        public IActionResult Index() => View();

        [HttpGet]
        public async Task<IActionResult> Courses()
        {
            try
            {
                await using var db = Db();
                var rows = await db.QueryAsync<PuzzleCourseDto>(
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
                var rows = await db.QueryAsync<PuzzleDto>(@"
                    SELECT p.pzid                               AS PuzzleId,
                           p.courseid                           AS CourseId,
                           c.coursename                         AS CourseName,
                           p.""Size""                           AS Size,
                           p.difficulty                         AS Difficulty,
                           p.answer                             AS Answer,
                           COALESCE(p.isactive = B'1', false)   AS IsActive,
                           p.entrydate                          AS EntryDate
                    FROM puzzlemaster p
                    LEFT JOIN courses c ON c.courseid = p.courseid
                    WHERE COALESCE(p.isdeleted, B'0') = B'0'
                    ORDER BY p.pzid DESC");
                return Result(true, "OK", rows);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load puzzles");
                return Result(false, "Failed to load puzzles.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> Save([FromBody] PuzzleSaveRequest req)
        {
            var size = req.Size?.Trim();
            var difficulty = req.Difficulty?.Trim();
            var answer = req.Answer?.Trim();

            if (req.CourseId <= 0) return Result(false, "Please select a course.");
            if (string.IsNullOrEmpty(size)) return Result(false, "Size is required.");
            if (size.Length > 50) return Result(false, "Size must be 50 characters or fewer.");
            if (string.IsNullOrEmpty(difficulty)) return Result(false, "Difficulty is required.");
            if (difficulty.Length > 50) return Result(false, "Difficulty must be 50 characters or fewer.");
            if (string.IsNullOrEmpty(answer)) return Result(false, "Answer is required.");
            if (answer.Length > 50) return Result(false, "Answer must be 50 characters or fewer.");

            try
            {
                await using var db = Db();

                if (await db.ExecuteScalarAsync<int>(
                        "SELECT COUNT(*) FROM courses WHERE courseid = @CourseId", new { req.CourseId }) == 0)
                    return Result(false, "Selected course does not exist.");

                var duplicate = await db.ExecuteScalarAsync<int>($@"
                    SELECT COUNT(*) FROM puzzlemaster
                    WHERE {NotDeleted}
                      AND courseid = @CourseId
                      AND lower(btrim(""Size"")) = lower(@size)
                      AND lower(btrim(difficulty)) = lower(@difficulty)
                      AND lower(btrim(answer)) = lower(@answer)
                      AND pzid <> @PuzzleId",
                    new { req.CourseId, size, difficulty, answer, req.PuzzleId });
                if (duplicate > 0)
                    return Result(false, "This puzzle already exists for the selected course.");

                if (req.PuzzleId == 0)
                {
                    await db.ExecuteAsync($@"
                        INSERT INTO puzzlemaster (""Size"", entrydate, courseid, difficulty, answer,
                                                  isactive, isdeleted, iscreatedby)
                        VALUES (@size, NOW(), @CourseId, @difficulty, @answer, {ActiveBit}, B'0', @userId)",
                        new { size, req.CourseId, difficulty, answer, req.IsActive, userId = CurrentUserId() });
                    return Result(true, "Puzzle added.");
                }

                var n = await db.ExecuteAsync($@"
                    UPDATE puzzlemaster
                       SET ""Size"" = @size, courseid = @CourseId, difficulty = @difficulty,
                           answer = @answer, isactive = {ActiveBit}
                     WHERE pzid = @PuzzleId AND {NotDeleted}",
                    new { size, req.CourseId, difficulty, answer, req.IsActive, req.PuzzleId });

                return n > 0 ? Result(true, "Puzzle updated.") : Result(false, "Puzzle not found.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save puzzle");
                return Result(false, "Failed to save puzzle.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> Delete([FromBody] PuzzleIdRequest req)
        {
            try
            {
                await using var db = Db();

                // Soft delete: the row and any history that points to it stay intact
                var n = await db.ExecuteAsync($@"
                    UPDATE puzzlemaster
                       SET isdeleted = B'1', isdeleteby = @userId, isactive = B'0'
                     WHERE pzid = @id AND {NotDeleted}",
                    new { id = req.Id, userId = CurrentUserId() });

                return n > 0 ? Result(true, "Puzzle deleted.") : Result(false, "Puzzle not found.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete puzzle {Id}", req.Id);
                return Result(false, "Failed to delete puzzle.");
            }
        }
    }
}