using System.Numerics;
using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace HemFoundation.Controllers
{
    public class Game24IdRequest
    {
        public int Id { get; set; }
    }

    public class Game24TopicSave
    {
        public int TopicId { get; set; }
        public string? TopicName { get; set; }
        public string? Description { get; set; }
        public bool IsActive { get; set; } = true;
    }

    public class Game24MasterSave
    {
        public int MasterId { get; set; }
        public int TopicId { get; set; }
        public string? GameLevel { get; set; }
        public int Number1 { get; set; }
        public int Number2 { get; set; }
        public int Number3 { get; set; }
        public int Number4 { get; set; }
        public int? CourseId { get; set; }
        public bool IsActive { get; set; } = true;
    }

    public class Game24CourseDto
    {
        public int CourseId { get; set; }
        public string? CourseName { get; set; }
    }

    public class Game24TopicDto
    {
        public int TopicId { get; set; }
        public string? TopicName { get; set; }
        public string? Description { get; set; }
        public bool IsActive { get; set; }
        public int GameCount { get; set; }
        public int PlayCount { get; set; }
    }

    public class Game24TopicUsageDto
    {
        public int Games { get; set; }
        public int Plays { get; set; }
    }

    public class Game24TopicLookupDto
    {
        public string? Name { get; set; }
        public bool IsActive { get; set; }
    }

    public class Game24MasterDto
    {
        public int MasterId { get; set; }
        public int TopicId { get; set; }
        public string? TopicName { get; set; }
        public string? GameLevel { get; set; }
        public int Number1 { get; set; }
        public int Number2 { get; set; }
        public int Number3 { get; set; }
        public int Number4 { get; set; }
        public int GameAnswer { get; set; }
        public int? CourseId { get; set; }
        public string? CourseName { get; set; }
        public bool IsActive { get; set; }
        public int PlayCount { get; set; }
    }

    [AutoValidateAntiforgeryToken]
    public class Game24MasterController : Controller
    {
        private readonly IConfiguration _config;
        private readonly ILogger<Game24MasterController> _logger;

        private static readonly JsonSerializerOptions CamelJson =
            new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        private const string ActiveBit = "CASE WHEN @IsActive THEN B'1' ELSE B'0' END";

        public Game24MasterController(
            IConfiguration config,
            ILogger<Game24MasterController> logger)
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

        [HttpGet]
        public IActionResult Index() => View();

        [HttpGet]
        public async Task<IActionResult> Courses()
        {
            try
            {
                await using var db = Db();
                var rows = await db.QueryAsync<Game24CourseDto>(
                    @"SELECT courseid AS CourseId, coursename AS CourseName
                      FROM courses
                      ORDER BY coursename");
                return Result(true, "OK", rows);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load Game24 courses.");
                return Result(false, "Failed to load courses.");
            }
        }

        // ---------------- TOPICS ----------------
        [HttpGet]
        public async Task<IActionResult> Topics()
        {
            try
            {
                await using var db = Db();
                var rows = await db.QueryAsync<Game24TopicDto>(@"
                    SELECT
                        t.gametopicid AS TopicId,
                        t.gametopicname AS TopicName,
                        t.gamedescription AS Description,
                        COALESCE(t.gametopicisactive = B'1', FALSE) AS IsActive,
                        (SELECT COUNT(*) FROM public.wj_game24 g
                         WHERE g.gametopicid = t.gametopicid)::int AS GameCount,
                        (SELECT COUNT(*)
                         FROM public.game24solution s
                         INNER JOIN public.wj_game24 g ON g.game24id = s.game24id
                         WHERE g.gametopicid = t.gametopicid)::int AS PlayCount
                    FROM public.wj_game24topic t
                    ORDER BY t.gametopicname");
                return Result(true, "OK", rows);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load Game24 topics.");
                return Result(false, "Failed to load topics.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> SaveTopic([FromBody] Game24TopicSave req)
        {
            var name = req.TopicName?.Trim();
            var description = req.Description?.Trim();

            if (string.IsNullOrWhiteSpace(name))
                return Result(false, "Topic name is required.");
            if (name.Length > 50)
                return Result(false, "Topic name must be 50 characters or fewer.");

            try
            {
                await using var db = Db();

                var duplicate = await db.ExecuteScalarAsync<int>(@"
                    SELECT COUNT(*)
                    FROM public.wj_game24topic
                    WHERE lower(btrim(gametopicname)) = lower(@name)
                      AND gametopicid <> @TopicId",
                    new { name, req.TopicId });

                if (duplicate > 0)
                    return Result(false, "A topic with this name already exists.");

                if (req.TopicId == 0)
                {
                    await db.ExecuteAsync($@"
                        INSERT INTO public.wj_game24topic
                            (gametopicname, gametopicisactive, gamedescription)
                        VALUES
                            (@name, {ActiveBit}, @description)",
                        new { name, description, req.IsActive });
                    return Result(true, "Topic added.");
                }

                var affected = await db.ExecuteAsync($@"
                    UPDATE public.wj_game24topic
                    SET gametopicname = @name,
                        gamedescription = @description,
                        gametopicisactive = {ActiveBit}
                    WHERE gametopicid = @TopicId",
                    new { name, description, req.IsActive, req.TopicId });

                return affected > 0
                    ? Result(true, "Topic updated.")
                    : Result(false, "Topic not found.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save Game24 topic.");
                return Result(false, "Failed to save topic.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> DeleteTopic([FromBody] Game24IdRequest req)
        {
            try
            {
                await using var db = Db();

                var usage = await db.QuerySingleOrDefaultAsync<Game24TopicUsageDto>(@"
                    SELECT
                        (SELECT COUNT(*) FROM public.wj_game24
                         WHERE gametopicid = @id)::int AS Games,
                        (SELECT COUNT(*)
                         FROM public.game24solution s
                         INNER JOIN public.wj_game24 g ON g.game24id = s.game24id
                         WHERE g.gametopicid = @id)::int AS Plays",
                    new { id = req.Id });

                if (usage.Games > 0)
                {
                    var message = usage.Plays > 0
                        ? $"This topic has {usage.Games} Game24 master entr(ies) and has been played {usage.Plays} time(s). It cannot be deleted. Deactivate it instead."
                        : $"This topic is used by {usage.Games} Game24 master entr(ies). Delete those entries first, or deactivate the topic.";
                    return Result(false, message);
                }

                // The conditional delete repeats the usage test in the DELETE statement.
                var affected = await db.ExecuteAsync(@"
                    DELETE FROM public.wj_game24topic t
                    WHERE t.gametopicid = @id
                      AND NOT EXISTS (
                          SELECT 1 FROM public.wj_game24 g
                          WHERE g.gametopicid = t.gametopicid
                      )
                      AND NOT EXISTS (
                          SELECT 1
                          FROM public.game24solution s
                          INNER JOIN public.wj_game24 g ON g.game24id = s.game24id
                          WHERE g.gametopicid = t.gametopicid
                      )",
                    new { id = req.Id });

                return affected > 0
                    ? Result(true, "Topic deleted.")
                    : Result(false, "Topic not found, or a Game24 entry was just added.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete Game24 topic {Id}.", req.Id);
                return Result(false, "Failed to delete topic. Check whether it is referenced by a Game24 master entry.");
            }
        }

        // ---------------- GAME24 MASTER ----------------
        [HttpGet]
        public async Task<IActionResult> Masters()
        {
            try
            {
                await using var db = Db();
                var rows = await db.QueryAsync<Game24MasterDto>(@"
                    SELECT
                        g.game24id AS MasterId,
                        g.gametopicid AS TopicId,
                        t.gametopicname AS TopicName,
                        g.game24level AS GameLevel,
                        g.gamenumber1 AS Number1,
                        g.gamenumber2 AS Number2,
                        g.gamenumber3 AS Number3,
                        g.gamenumber4 AS Number4,
                        g.gameanswer AS GameAnswer,
                        g.courseid AS CourseId,
                        COALESCE(g.coursename, c.coursename) AS CourseName,
                        COALESCE(g.gameisactive = B'1', FALSE) AS IsActive,
                        (SELECT COUNT(*) FROM public.game24solution s
                         WHERE s.game24id = g.game24id)::int AS PlayCount
                    FROM public.wj_game24 g
                    LEFT JOIN public.wj_game24topic t ON t.gametopicid = g.gametopicid
                    LEFT JOIN public.courses c ON c.courseid = g.courseid
                    ORDER BY g.game24id DESC");
                return Result(true, "OK", rows);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load Game24 master entries.");
                return Result(false, "Failed to load master entries.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> SaveMaster([FromBody] Game24MasterSave req)
        {
            var level = req.GameLevel?.Trim();

            if (req.TopicId <= 0)
                return Result(false, "Please select a topic.");
            if (level is not ("Easy" or "Medium" or "Hard"))
                return Result(false, "Please select a valid game level: Easy, Medium or Hard.");

            var numbers = new[] { req.Number1, req.Number2, req.Number3, req.Number4 };
            if (numbers.Any(n => n < 0 || n > 99))
                return Result(false, "Each number must be between 0 and 99.");

            if (!CanMake24(numbers))
                return Result(false, "These four numbers cannot make 24 using +, −, × and ÷. Please enter a solvable combination.");

            try
            {
                await using var db = Db();

                var topic = await db.QuerySingleOrDefaultAsync<Game24TopicLookupDto>(@"
                    SELECT gametopicname AS Name,
                           COALESCE(gametopicisactive = B'1', FALSE) AS IsActive
                    FROM public.wj_game24topic
                    WHERE gametopicid = @TopicId",
                    new { req.TopicId });

                if (topic == null || string.IsNullOrWhiteSpace(topic.Name))
                    return Result(false, "Selected topic does not exist.");
                if (!topic.IsActive && req.MasterId == 0)
                    return Result(false, "Selected topic is inactive. Activate it before adding new games.");

                string? courseName = null;
                int? courseId = req.CourseId is > 0 ? req.CourseId : null;

                if (courseId.HasValue)
                {
                    courseName = await db.ExecuteScalarAsync<string?>(
                        "SELECT coursename FROM public.courses WHERE courseid = @courseId",
                        new { courseId });

                    if (courseName == null)
                        return Result(false, "Selected course does not exist.");
                }

                var duplicate = await db.ExecuteScalarAsync<int>(@"
                    SELECT COUNT(*)
                    FROM public.wj_game24
                    WHERE gametopicid = @TopicId
                      AND lower(btrim(game24level)) = lower(@level)
                      AND gamenumber1 = @Number1
                      AND gamenumber2 = @Number2
                      AND gamenumber3 = @Number3
                      AND gamenumber4 = @Number4
                      AND courseid IS NOT DISTINCT FROM @courseId
                      AND game24id <> @MasterId",
                    new
                    {
                        req.TopicId,
                        level,
                        req.Number1,
                        req.Number2,
                        req.Number3,
                        req.Number4,
                        courseId,
                        req.MasterId
                    });

                if (duplicate > 0)
                    return Result(false, "This topic already has the same four numbers, level and course.");

                var p = new
                {
                    req.TopicId,
                    level,
                    req.Number1,
                    req.Number2,
                    req.Number3,
                    req.Number4,
                    answer = 24,
                    courseId,
                    courseName,
                    req.IsActive,
                    req.MasterId
                };

                if (req.MasterId == 0)
                {
                    await db.ExecuteAsync($@"
                        INSERT INTO public.wj_game24
                            (gametopicid, game24level, gamenumber1, gamenumber2,
                             gamenumber3, gamenumber4, gameanswer, gameisactive,
                             courseid, coursename)
                        VALUES
                            (@TopicId, @level, @Number1, @Number2,
                             @Number3, @Number4, @answer, {ActiveBit},
                             @courseId, @courseName)",
                        p);

                    return Result(true, "Game24 master entry added. Calculated answer: 24.");
                }

                var affected = await db.ExecuteAsync($@"
                    UPDATE public.wj_game24
                    SET gametopicid = @TopicId,
                        game24level = @level,
                        gamenumber1 = @Number1,
                        gamenumber2 = @Number2,
                        gamenumber3 = @Number3,
                        gamenumber4 = @Number4,
                        gameanswer = @answer,
                        gameisactive = {ActiveBit},
                        courseid = @courseId,
                        coursename = @courseName
                    WHERE game24id = @MasterId",
                    p);

                return affected > 0
                    ? Result(true, "Game24 master entry updated. Calculated answer: 24.")
                    : Result(false, "Game24 master entry not found.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save Game24 master entry.");
                return Result(false, "Failed to save Game24 master entry.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> DeleteMaster([FromBody] Game24IdRequest req)
        {
            try
            {
                await using var db = Db();

                var plays = await db.ExecuteScalarAsync<int>(@"
                    SELECT COUNT(*)
                    FROM public.game24solution
                    WHERE game24id = @id",
                    new { id = req.Id });

                if (plays > 0)
                    return Result(false, $"This Game24 entry has been played {plays} time(s) and cannot be deleted. Deactivate it instead.");

                var affected = await db.ExecuteAsync(@"
                    DELETE FROM public.wj_game24 g
                    WHERE g.game24id = @id
                      AND NOT EXISTS (
                          SELECT 1 FROM public.game24solution s
                          WHERE s.game24id = g.game24id
                      )",
                    new { id = req.Id });

                return affected > 0
                    ? Result(true, "Game24 master entry deleted.")
                    : Result(false, "Entry not found, or it was just played.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete Game24 master entry {Id}.", req.Id);
                return Result(false, "Failed to delete master entry. Check whether students have played it.");
            }
        }

        // Exact rational arithmetic avoids floating-point rounding errors.
        private readonly record struct Fraction(BigInteger N, BigInteger D)
        {
            public static Fraction Create(BigInteger n, BigInteger d)
            {
                if (d.IsZero) throw new DivideByZeroException();
                if (d.Sign < 0) { n = -n; d = -d; }
                var gcd = BigInteger.GreatestCommonDivisor(BigInteger.Abs(n), d);
                return new Fraction(n / gcd, d / gcd);
            }

            public static Fraction FromInt(int value) => Create(value, BigInteger.One);
            public bool Is24 => N == 24 * D;
        }

        private static bool CanMake24(IEnumerable<int> values)
        {
            var list = values.Select(Fraction.FromInt).ToList();
            return Solve24(list);
        }

        private static bool Solve24(List<Fraction> values)
        {
            if (values.Count == 1)
                return values[0].Is24;

            for (var i = 0; i < values.Count; i++)
            {
                for (var j = i + 1; j < values.Count; j++)
                {
                    var a = values[i];
                    var b = values[j];

                    var rest = new List<Fraction>();
                    for (var k = 0; k < values.Count; k++)
                        if (k != i && k != j) rest.Add(values[k]);

                    var candidates = new List<Fraction>
                    {
                        Fraction.Create(a.N * b.D + b.N * a.D, a.D * b.D),
                        Fraction.Create(a.N * b.D - b.N * a.D, a.D * b.D),
                        Fraction.Create(b.N * a.D - a.N * b.D, a.D * b.D),
                        Fraction.Create(a.N * b.N, a.D * b.D)
                    };

                    if (!b.N.IsZero)
                        candidates.Add(Fraction.Create(a.N * b.D, a.D * b.N));
                    if (!a.N.IsZero)
                        candidates.Add(Fraction.Create(b.N * a.D, b.D * a.N));

                    foreach (var candidate in candidates)
                    {
                        rest.Add(candidate);
                        if (Solve24(rest)) return true;
                        rest.RemoveAt(rest.Count - 1);
                    }
                }
            }

            return false;
        }
    }
}
