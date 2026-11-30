using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace HemFoundation.Controllers
{
    public class FutoshikiIdRequest
    {
        public int Id { get; set; }
    }

    public class FutoshikiCourseDto
    {
        public int CourseId { get; set; }
        public string? CourseName { get; set; }
    }

    public class FutoshikiMasterSave
    {
        public int Fid { get; set; }
        public int? CourseId { get; set; }
        public string? FSize { get; set; }
        public string? FDifficulty { get; set; }
        public string? FTopicName { get; set; }
        public bool IsActive { get; set; } = true;

        // Saved together with Master in futoshiki_transaction & futoshiki_solution
        public string? FTarget1 { get; set; }
        public string? FTarget2 { get; set; }
        public string? FTarget3 { get; set; }
        public string? FTarget4 { get; set; }
        public string? FTarget5 { get; set; }
        public string? FTarget6 { get; set; }
        public string? FTarget7 { get; set; }

        public int? S1 { get; set; }
        public int? S2 { get; set; }
        public int? S3 { get; set; }
        public int? S4 { get; set; }
    }

    public class FutoshikiMasterDto
    {
        public int Fid { get; set; }
        public int? CourseId { get; set; }
        public string? CourseName { get; set; }
        public string? FSize { get; set; }
        public string? FDifficulty { get; set; }
        public string? FTopicName { get; set; }
        public bool IsActive { get; set; }
        public int TransactionCount { get; set; }
        public int SolutionCount { get; set; }
        public int PlayCount { get; set; }

        public int? Ftid { get; set; }
        public string? FTarget1 { get; set; }
        public string? FTarget2 { get; set; }
        public string? FTarget3 { get; set; }
        public string? FTarget4 { get; set; }
        public string? FTarget5 { get; set; }
        public string? FTarget6 { get; set; }
        public string? FTarget7 { get; set; }

        public int? Fsid { get; set; }
        public int? S1 { get; set; }
        public int? S2 { get; set; }
        public int? S3 { get; set; }
        public int? S4 { get; set; }
    }

    public class FutoshikiMasterUsageDto
    {
        public int Transactions { get; set; }
        public int Solutions { get; set; }
        public int Plays { get; set; }
    }

    public class FutoshikiTransactionSave
    {
        public int Ftid { get; set; }
        public int Fid { get; set; }
        public string? FTarget1 { get; set; }
        public string? FTarget2 { get; set; }
        public string? FTarget3 { get; set; }
        public string? FTarget4 { get; set; }
        public string? FTarget5 { get; set; }
        public string? FTarget6 { get; set; }
        public string? FTarget7 { get; set; }
    }

    public class FutoshikiTransactionDto
    {
        public int Ftid { get; set; }
        public int Fid { get; set; }
        public int? CourseId { get; set; }
        public string? CourseName { get; set; }
        public string? FTopicName { get; set; }
        public string? FSize { get; set; }
        public string? FDifficulty { get; set; }
        public string? FTarget1 { get; set; }
        public string? FTarget2 { get; set; }
        public string? FTarget3 { get; set; }
        public string? FTarget4 { get; set; }
        public string? FTarget5 { get; set; }
        public string? FTarget6 { get; set; }
        public string? FTarget7 { get; set; }
        public int PlayCount { get; set; }
    }

    public class FutoshikiSolutionSave
    {
        public int Fsid { get; set; }
        public int Fid { get; set; }
        public int? S1 { get; set; }
        public int? S2 { get; set; }
        public int? S3 { get; set; }
        public int? S4 { get; set; }
    }

    public class FutoshikiSolutionDto
    {
        public int Fsid { get; set; }
        public int Fid { get; set; }
        public int? CourseId { get; set; }
        public string? CourseName { get; set; }
        public string? FTopicName { get; set; }
        public string? FSize { get; set; }
        public string? FDifficulty { get; set; }
        public int? S1 { get; set; }
        public int? S2 { get; set; }
        public int? S3 { get; set; }
        public int? S4 { get; set; }
        public int PlayCount { get; set; }
    }

    [AutoValidateAntiforgeryToken]
    public class FutoshikiMasterController : Controller
    {
        private readonly IConfiguration _config;
        private readonly ILogger<FutoshikiMasterController> _logger;

        private static readonly JsonSerializerOptions CamelJson =
            new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        private const string ActiveBit = "CASE WHEN @IsActive THEN B'1' ELSE B'0' END";

        public FutoshikiMasterController(
            IConfiguration config,
            ILogger<FutoshikiMasterController> logger)
        {
            _config = config;
            _logger = logger;
        }

        private NpgsqlConnection Db() =>
            new(_config.GetConnectionString("DefaultConnection"));

        private int CurrentUserId() =>
            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;

        private JsonResult Result(bool success, string message, object? data = null) =>
            Json(new { success, message, data }, CamelJson);

        private static string NormalizeSize(string? raw)
        {
            var s = (raw ?? "").Trim().ToUpperInvariant().Replace("×", "*").Replace("X", "*");
            return s switch
            {
                "3*3" => "3*3",
                "4*4" => "4*4",
                "5*5" => "5*5",
                _ => ""
            };
        }

        [HttpGet]
        public IActionResult Index() => View();

        [HttpGet]
        public async Task<IActionResult> Courses()
        {
            try
            {
                await using var db = Db();
                var rows = await db.QueryAsync<FutoshikiCourseDto>(
                    @"SELECT courseid AS CourseId, coursename AS CourseName
                      FROM public.courses
                      ORDER BY coursename");
                return Result(true, "OK", rows);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load Futoshiki courses.");
                return Result(false, "Failed to load courses.");
            }
        }

        // ---------------- FUTOSHIKI MASTER (SAVES MASTER + TRANSACTION + SOLUTION TOGETHER) ----------------
        [HttpGet]
        public async Task<IActionResult> Masters()
        {
            try
            {
                await using var db = Db();
                var rows = await db.QueryAsync<FutoshikiMasterDto>(@"
                    SELECT
                        m.fid AS Fid,
                        m.courseid AS CourseId,
                        c.coursename AS CourseName,
                        m.fsize AS FSize,
                        m.fdifficulty AS FDifficulty,
                        m.ftopicname AS FTopicName,
                        COALESCE(m.fisactive = B'1', FALSE) AS IsActive,
                        (SELECT COUNT(*) FROM public.futoshiki_transaction tr
                         WHERE tr.fid = m.fid)::int AS TransactionCount,
                        (SELECT COUNT(*) FROM public.futoshiki_solution sl
                         WHERE sl.fid = m.fid)::int AS SolutionCount,
                        (SELECT COUNT(*) FROM public.futoshiki_answer ans
                         WHERE ans.fid = m.fid)::int AS PlayCount,
                        tr1.ftid AS Ftid,
                        tr1.ftarget1 AS FTarget1,
                        tr1.ftarget2 AS FTarget2,
                        tr1.ftarget3 AS FTarget3,
                        tr1.ftarget4 AS FTarget4,
                        tr1.ftarget5 AS FTarget5,
                        tr1.ftarget6 AS FTarget6,
                        tr1.ftarget7 AS FTarget7,
                        sl1.fsid AS Fsid,
                        sl1.s1 AS S1,
                        sl1.s2 AS S2,
                        sl1.s3 AS S3,
                        sl1.s4 AS S4
                    FROM public.futoshiki_master m
                    LEFT JOIN public.courses c ON c.courseid = m.courseid
                    LEFT JOIN LATERAL (
                        SELECT * FROM public.futoshiki_transaction t
                        WHERE t.fid = m.fid
                        ORDER BY t.ftid
                        LIMIT 1
                    ) tr1 ON TRUE
                    LEFT JOIN LATERAL (
                        SELECT * FROM public.futoshiki_solution s
                        WHERE s.fid = m.fid
                        ORDER BY s.fsid
                        LIMIT 1
                    ) sl1 ON TRUE
                    ORDER BY m.fid DESC");
                return Result(true, "OK", rows);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load Futoshiki master entries.");
                return Result(false, "Failed to load Futoshiki master entries.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> SaveMaster([FromBody] FutoshikiMasterSave req)
        {
            var topicName = req.FTopicName?.Trim();
            var fSize = NormalizeSize(req.FSize);
            var difficulty = req.FDifficulty?.Trim();
            int? courseId = req.CourseId is > 0 ? req.CourseId : null;

            if (string.IsNullOrWhiteSpace(topicName))
                return Result(false, "Topic name is required.");
            if (topicName.Length > 50)
                return Result(false, "Topic name must be 50 characters or fewer.");
            if (string.IsNullOrEmpty(fSize))
                return Result(false, "Please select a valid grid size: 3*3, 4*4 or 5*5.");
            if (difficulty is not ("Easy" or "Medium" or "Hard"))
                return Result(false, "Please select a valid difficulty level: Easy, Medium or Hard.");

            var targets = new[]
            {
                req.FTarget1?.Trim(), req.FTarget2?.Trim(), req.FTarget3?.Trim(),
                req.FTarget4?.Trim(), req.FTarget5?.Trim(), req.FTarget6?.Trim(),
                req.FTarget7?.Trim()
            };

            if (targets.Any(t => t is { Length: > 50 }))
                return Result(false, "Each target box must be 50 characters or fewer.");

            var sols = new[] { req.S1, req.S2, req.S3, req.S4 };

            try
            {
                await using var db = Db();
                await db.OpenAsync();
                await using var tx = await db.BeginTransactionAsync();

                if (courseId.HasValue)
                {
                    var existsCourse = await db.ExecuteScalarAsync<int>(
                        "SELECT COUNT(*) FROM public.courses WHERE courseid = @courseId",
                        new { courseId }, tx);
                    if (existsCourse == 0)
                        return Result(false, "Selected course does not exist.");
                }

                var duplicate = await db.ExecuteScalarAsync<int>(@"
                    SELECT COUNT(*)
                    FROM public.futoshiki_master
                    WHERE lower(btrim(ftopicname)) = lower(@topicName)
                      AND lower(btrim(COALESCE(fsize, ''))) = lower(@fSize)
                      AND lower(btrim(COALESCE(fdifficulty, ''))) = lower(@difficulty)
                      AND courseid IS NOT DISTINCT FROM @courseId
                      AND fid <> @Fid",
                    new { topicName, fSize, difficulty, courseId, req.Fid }, tx);

                if (duplicate > 0)
                    return Result(false, "A Futoshiki master entry with the same topic, size, difficulty and course already exists.");

                int fid = req.Fid;
                var p = new { req.Fid, courseId, fSize, difficulty, topicName, req.IsActive };

                if (fid == 0)
                {
                    fid = await db.ExecuteScalarAsync<int>($@"
                        INSERT INTO public.futoshiki_master
                            (courseid, fsize, fdifficulty, fisactive, ftopicname)
                        VALUES
                            (@courseId, @fSize, @difficulty, {ActiveBit}, @topicName)
                        RETURNING fid",
                        p, tx);
                }
                else
                {
                    var affected = await db.ExecuteAsync($@"
                        UPDATE public.futoshiki_master
                        SET courseid = @courseId,
                            fsize = @fSize,
                            fdifficulty = @difficulty,
                            fisactive = {ActiveBit},
                            ftopicname = @topicName
                        WHERE fid = @Fid",
                        p, tx);

                    if (affected == 0)
                        return Result(false, "Futoshiki master entry not found.");
                }

                // Upsert Transaction (Target 1..7) together with Master
                var existingTrId = await db.ExecuteScalarAsync<int?>(
                    "SELECT ftid FROM public.futoshiki_transaction WHERE fid = @fid ORDER BY ftid LIMIT 1",
                    new { fid }, tx);

                var tp = new
                {
                    ftid = existingTrId,
                    fid,
                    t1 = string.IsNullOrWhiteSpace(targets[0]) ? null : targets[0],
                    t2 = string.IsNullOrWhiteSpace(targets[1]) ? null : targets[1],
                    t3 = string.IsNullOrWhiteSpace(targets[2]) ? null : targets[2],
                    t4 = string.IsNullOrWhiteSpace(targets[3]) ? null : targets[3],
                    t5 = string.IsNullOrWhiteSpace(targets[4]) ? null : targets[4],
                    t6 = string.IsNullOrWhiteSpace(targets[5]) ? null : targets[5],
                    t7 = string.IsNullOrWhiteSpace(targets[6]) ? null : targets[6]
                };

                if (existingTrId.HasValue)
                {
                    await db.ExecuteAsync(@"
                        UPDATE public.futoshiki_transaction
                        SET ftarget1 = @t1, ftarget2 = @t2, ftarget3 = @t3,
                            ftarget4 = @t4, ftarget5 = @t5, ftarget6 = @t6, ftarget7 = @t7
                        WHERE ftid = @ftid", tp, tx);
                }
                else
                {
                    await db.ExecuteAsync(@"
                        INSERT INTO public.futoshiki_transaction
                            (fid, ftarget1, ftarget2, ftarget3, ftarget4, ftarget5, ftarget6, ftarget7)
                        VALUES
                            (@fid, @t1, @t2, @t3, @t4, @t5, @t6, @t7)", tp, tx);
                }

                // Upsert Solution (S1..S4) together with Master
                var existingSlId = await db.ExecuteScalarAsync<int?>(
                    "SELECT fsid FROM public.futoshiki_solution WHERE fid = @fid ORDER BY fsid LIMIT 1",
                    new { fid }, tx);

                var sp = new
                {
                    fsid = existingSlId,
                    fid,
                    s1 = sols[0],
                    s2 = sols[1],
                    s3 = sols[2],
                    s4 = sols[3]
                };

                if (existingSlId.HasValue)
                {
                    await db.ExecuteAsync(@"
                        UPDATE public.futoshiki_solution
                        SET s1 = @s1, s2 = @s2, s3 = @s3, s4 = @s4
                        WHERE fsid = @fsid", sp, tx);
                }
                else
                {
                    await db.ExecuteAsync(@"
                        INSERT INTO public.futoshiki_solution
                            (fid, s1, s2, s3, s4)
                        VALUES
                            (@fid, @s1, @s2, @s3, @s4)", sp, tx);
                }

                await tx.CommitAsync();
                return Result(true, req.Fid == 0
                    ? "Futoshiki master, transaction and solution saved."
                    : "Futoshiki master, transaction and solution updated.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save Futoshiki master, transaction and solution.");
                return Result(false, "Failed to save Futoshiki master entry.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> DeleteMaster([FromBody] FutoshikiIdRequest req)
        {
            try
            {
                await using var db = Db();

                var usage = await db.QuerySingleOrDefaultAsync<FutoshikiMasterUsageDto>(@"
                    SELECT
                        (SELECT COUNT(*) FROM public.futoshiki_transaction WHERE fid = @id)::int AS Transactions,
                        (SELECT COUNT(*) FROM public.futoshiki_solution WHERE fid = @id)::int AS Solutions,
                        (SELECT COUNT(*) FROM public.futoshiki_answer WHERE fid = @id)::int AS Plays",
                    new { id = req.Id });

                if (usage != null && (usage.Transactions > 0 || usage.Solutions > 0 || usage.Plays > 0))
                {
                    var reasons = new List<string>();
                    if (usage.Transactions > 0) reasons.Add($"{usage.Transactions} transaction entr(ies)");
                    if (usage.Solutions > 0) reasons.Add($"{usage.Solutions} solution entr(ies)");
                    if (usage.Plays > 0) reasons.Add($"{usage.Plays} user play/answer record(s)");

                    return Result(false,
                        $"Cannot delete this Futoshiki master because it has {string.Join(", ", reasons)}. Deactivate it instead.");
                }

                var affected = await db.ExecuteAsync(@"
                    DELETE FROM public.futoshiki_master m
                    WHERE m.fid = @id
                      AND NOT EXISTS (SELECT 1 FROM public.futoshiki_transaction tr WHERE tr.fid = m.fid)
                      AND NOT EXISTS (SELECT 1 FROM public.futoshiki_solution sl WHERE sl.fid = m.fid)
                      AND NOT EXISTS (SELECT 1 FROM public.futoshiki_answer ans WHERE ans.fid = m.fid)",
                    new { id = req.Id });

                return affected > 0
                    ? Result(true, "Futoshiki master entry deleted.")
                    : Result(false, "Entry not found, or related transaction/solution/play records exist.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete Futoshiki master {Id}.", req.Id);
                return Result(false, "Failed to delete Futoshiki master entry.");
            }
        }

        // ---------------- FUTOSHIKI TRANSACTION ----------------
        // ---------------- FUTOSHIKI TRANSACTION ----------------
        [HttpGet]
        public async Task<IActionResult> Transactions()
        {
            try
            {
                await using var db = Db();
                var rows = await db.QueryAsync<FutoshikiTransactionDto>(@"
                    SELECT
                        tr.ftid AS Ftid,
                        tr.fid AS Fid,
                        m.courseid AS CourseId,
                        c.coursename AS CourseName,
                        m.ftopicname AS FTopicName,
                        m.fsize AS FSize,
                        m.fdifficulty AS FDifficulty,
                        tr.ftarget1 AS FTarget1,
                        tr.ftarget2 AS FTarget2,
                        tr.ftarget3 AS FTarget3,
                        tr.ftarget4 AS FTarget4,
                        tr.ftarget5 AS FTarget5,
                        tr.ftarget6 AS FTarget6,
                        tr.ftarget7 AS FTarget7,
                        (SELECT COUNT(*) FROM public.futoshiki_answer ans
                         WHERE ans.fid = tr.fid)::int AS PlayCount
                    FROM public.futoshiki_transaction tr
                    INNER JOIN public.futoshiki_master m ON m.fid = tr.fid
                    LEFT JOIN public.courses c ON c.courseid = m.courseid
                    ORDER BY tr.ftid ASC");
                return Result(true, "OK", rows);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load Futoshiki transactions.");
                return Result(false, "Failed to load Futoshiki transactions.");
            }
        }
        [HttpPost]
        public async Task<IActionResult> SaveTransaction([FromBody] FutoshikiTransactionSave req)
        {
            if (req.Fid <= 0)
                return Result(false, "Please select a Futoshiki master entry.");

            var targets = new[]
            {
                req.FTarget1?.Trim(), req.FTarget2?.Trim(), req.FTarget3?.Trim(),
                req.FTarget4?.Trim(), req.FTarget5?.Trim(), req.FTarget6?.Trim(),
                req.FTarget7?.Trim()
            };

            if (targets.Any(t => t is { Length: > 50 }))
                return Result(false, "Each target box must be 50 characters or fewer.");

            try
            {
                await using var db = Db();

                var masterExists = await db.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM public.futoshiki_master WHERE fid = @Fid",
                    new { req.Fid });
                if (masterExists == 0)
                    return Result(false, "Selected Futoshiki master entry does not exist.");

                var p = new
                {
                    req.Ftid,
                    req.Fid,
                    t1 = string.IsNullOrWhiteSpace(targets[0]) ? null : targets[0],
                    t2 = string.IsNullOrWhiteSpace(targets[1]) ? null : targets[1],
                    t3 = string.IsNullOrWhiteSpace(targets[2]) ? null : targets[2],
                    t4 = string.IsNullOrWhiteSpace(targets[3]) ? null : targets[3],
                    t5 = string.IsNullOrWhiteSpace(targets[4]) ? null : targets[4],
                    t6 = string.IsNullOrWhiteSpace(targets[5]) ? null : targets[5],
                    t7 = string.IsNullOrWhiteSpace(targets[6]) ? null : targets[6]
                };

                if (req.Ftid == 0)
                {
                    await db.ExecuteAsync(@"
                        INSERT INTO public.futoshiki_transaction
                            (fid, ftarget1, ftarget2, ftarget3, ftarget4, ftarget5, ftarget6, ftarget7)
                        VALUES
                            (@Fid, @t1, @t2, @t3, @t4, @t5, @t6, @t7)",
                        p);
                    return Result(true, "Futoshiki transaction saved.");
                }

                var affected = await db.ExecuteAsync(@"
                    UPDATE public.futoshiki_transaction
                    SET fid = @Fid,
                        ftarget1 = @t1,
                        ftarget2 = @t2,
                        ftarget3 = @t3,
                        ftarget4 = @t4,
                        ftarget5 = @t5,
                        ftarget6 = @t6,
                        ftarget7 = @t7
                    WHERE ftid = @Ftid",
                    p);

                return affected > 0
                    ? Result(true, "Futoshiki transaction updated.")
                    : Result(false, "Futoshiki transaction not found.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save Futoshiki transaction.");
                return Result(false, "Failed to save Futoshiki transaction.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> DeleteTransaction([FromBody] FutoshikiIdRequest req)
        {
            try
            {
                await using var db = Db();

                var plays = await db.ExecuteScalarAsync<int>(@"
                    SELECT COUNT(*)
                    FROM public.futoshiki_answer ans
                    INNER JOIN public.futoshiki_transaction tr ON tr.fid = ans.fid
                    WHERE tr.ftid = @id",
                    new { id = req.Id });

                if (plays > 0)
                    return Result(false, $"Users have played this Futoshiki puzzle {plays} time(s). Transaction cannot be deleted.");

                var affected = await db.ExecuteAsync(@"
                    DELETE FROM public.futoshiki_transaction tr
                    WHERE tr.ftid = @id
                      AND NOT EXISTS (
                          SELECT 1 FROM public.futoshiki_answer ans
                          WHERE ans.fid = tr.fid
                      )",
                    new { id = req.Id });

                return affected > 0
                    ? Result(true, "Futoshiki transaction deleted.")
                    : Result(false, "Transaction not found, or users have played against it.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete Futoshiki transaction {Id}.", req.Id);
                return Result(false, "Failed to delete Futoshiki transaction.");
            }
        }

        // ---------------- FUTOSHIKI SOLUTION ----------------
        // ---------------- FUTOSHIKI SOLUTION ----------------
        [HttpGet]
        public async Task<IActionResult> Solutions()
        {
            try
            {
                await using var db = Db();
                var rows = await db.QueryAsync<FutoshikiSolutionDto>(@"
                    SELECT
                        sl.fsid AS Fsid,
                        sl.fid AS Fid,
                        m.courseid AS CourseId,
                        c.coursename AS CourseName,
                        m.ftopicname AS FTopicName,
                        m.fsize AS FSize,
                        m.fdifficulty AS FDifficulty,
                        sl.s1 AS S1,
                        sl.s2 AS S2,
                        sl.s3 AS S3,
                        sl.s4 AS S4,
                        (SELECT COUNT(*) FROM public.futoshiki_answer ans
                         WHERE ans.fid = sl.fid)::int AS PlayCount
                    FROM public.futoshiki_solution sl
                    INNER JOIN public.futoshiki_master m ON m.fid = sl.fid
                    LEFT JOIN public.courses c ON c.courseid = m.courseid
                    ORDER BY sl.fsid ASC");
                return Result(true, "OK", rows);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load Futoshiki solutions.");
                return Result(false, "Failed to load Futoshiki solutions.");
            }
        }
        [HttpPost]
        public async Task<IActionResult> SaveSolution([FromBody] FutoshikiSolutionSave req)
        {
            if (req.Fid <= 0)
                return Result(false, "Please select a Futoshiki master entry.");

            try
            {
                await using var db = Db();

                var masterExists = await db.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM public.futoshiki_master WHERE fid = @Fid",
                    new { req.Fid });
                if (masterExists == 0)
                    return Result(false, "Selected Futoshiki master entry does not exist.");

                var p = new { req.Fsid, req.Fid, req.S1, req.S2, req.S3, req.S4 };

                if (req.Fsid == 0)
                {
                    await db.ExecuteAsync(@"
                        INSERT INTO public.futoshiki_solution
                            (fid, s1, s2, s3, s4)
                        VALUES
                            (@Fid, @S1, @S2, @S3, @S4)",
                        p);
                    return Result(true, "Futoshiki solution saved.");
                }

                var affected = await db.ExecuteAsync(@"
                    UPDATE public.futoshiki_solution
                    SET fid = @Fid,
                        s1 = @S1,
                        s2 = @S2,
                        s3 = @S3,
                        s4 = @S4
                    WHERE fsid = @Fsid",
                    p);

                return affected > 0
                    ? Result(true, "Futoshiki solution updated.")
                    : Result(false, "Futoshiki solution not found.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save Futoshiki solution.");
                return Result(false, "Failed to save Futoshiki solution.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> DeleteSolution([FromBody] FutoshikiIdRequest req)
        {
            try
            {
                await using var db = Db();

                var plays = await db.ExecuteScalarAsync<int>(@"
                    SELECT COUNT(*)
                    FROM public.futoshiki_answer ans
                    INNER JOIN public.futoshiki_solution sl ON sl.fid = ans.fid
                    WHERE sl.fsid = @id",
                    new { id = req.Id });

                if (plays > 0)
                    return Result(false, $"Users have played this Futoshiki puzzle {plays} time(s). Solution cannot be deleted.");

                var affected = await db.ExecuteAsync(@"
                    DELETE FROM public.futoshiki_solution sl
                    WHERE sl.fsid = @id
                      AND NOT EXISTS (
                          SELECT 1 FROM public.futoshiki_answer ans
                          WHERE ans.fid = sl.fid
                      )",
                    new { id = req.Id });

                return affected > 0
                    ? Result(true, "Futoshiki solution deleted.")
                    : Result(false, "Solution not found, or users have played against it.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete Futoshiki solution {Id}.", req.Id);
                return Result(false, "Failed to delete Futoshiki solution.");
            }
        }
    }
}