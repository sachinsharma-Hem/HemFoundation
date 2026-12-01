using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace HemFoundation.Controllers
{
    public class KenIdRequest { public int Id { get; set; } }
    public class KenCourseDto { public int CourseId { get; set; } public string? CourseName { get; set; } }

    public class KenSave
    {
        public int KenId { get; set; }
        public int CourseId { get; set; }
        public int Size { get; set; }          // 3, 4 or 5  (3 = 3x3, 4 = 4x4, 5 = 5x5)
        public string? Operation { get; set; }
        public int Difficulty { get; set; }    // 1 Easy, 2 Moderate, 3 Hard
        public bool IsActive { get; set; } = true;
        public List<List<string?>>? Target { get; set; }
        public List<List<string?>>? Cage { get; set; }
        public List<List<int?>>? Solution { get; set; }
    }

    // Values exactly as stored: "3","4","5" and "1","2","3"
    public class KenRowDto
    {
        public int KenId { get; set; }
        public int? CourseId { get; set; }
        public string? CourseName { get; set; }
        public string? RawSize { get; set; }
        public string? Operation { get; set; }
        public string? RawDifficulty { get; set; }
        public bool IsActive { get; set; }
        public int PlayCount { get; set; }
    }

    public class KenTRow { public string? T1 { get; set; } public string? T2 { get; set; } public string? T3 { get; set; } public string? T4 { get; set; } public string? T5 { get; set; } }
    public class KenCRow { public string? C1 { get; set; } public string? C2 { get; set; } public string? C3 { get; set; } public string? C4 { get; set; } public string? C5 { get; set; } }
    public class KenSRow { public int? S1 { get; set; } public int? S2 { get; set; } public int? S3 { get; set; } public int? S4 { get; set; } public int? S5 { get; set; } }

    
    [AutoValidateAntiforgeryToken]
    public class KenKenMasterController : Controller
    {
        private readonly IConfiguration _config;
        private readonly ILogger<KenKenMasterController> _logger;

        private static readonly JsonSerializerOptions CamelJson =
            new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        private const string ActiveBit = "CASE WHEN @IsActive THEN B'1' ELSE B'0' END";
        private static readonly Regex TargetRx = new(@"^(\d{1,3})([+\-x/])?$", RegexOptions.Compiled);
        private static readonly Regex LabelRx = new(@"^[A-Z0-9]{1,2}$", RegexOptions.Compiled);
        private static readonly string[] Operations = { "+", "+-", "*/", "+-*/" };

        public KenKenMasterController(IConfiguration config, ILogger<KenKenMasterController> logger)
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

        // Stored "3" / "4" / "5" -> number, anything else -> null
        private static int? ParseSize(string? s) =>
            int.TryParse(s?.Trim(), out var n) && n is >= 3 and <= 5 ? n : null;

        // Stored "1" / "2" / "3" -> number, anything else -> null
        private static int? ParseDifficulty(string? s) =>
            int.TryParse(s?.Trim(), out var n) && n is >= 1 and <= 3 ? n : null;

        private static string DifficultyLabel(int? d) => d switch { 1 => "Easy", 2 => "Moderate", 3 => "Hard", _ => "" };

        private static string NormTarget(string? s) =>
            (s ?? "").Trim().ToLowerInvariant().Replace(" ", "").Replace("*", "x").Replace("×", "x").Replace("÷", "/");

        private static bool Shape<T>(List<List<T>>? g, int n) =>
            g != null && g.Count >= n && g.Take(n).All(r => r != null && r.Count >= n);

        [HttpGet]
        public IActionResult Index() => View();

        [HttpGet]
        public async Task<IActionResult> Courses()
        {
            try
            {
                await using var db = Db();
                var rows = await db.QueryAsync<KenCourseDto>(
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
                var rows = await db.QueryAsync<KenRowDto>(@"
                    SELECT m.kmid                              AS KenId,
                           m.courseid                          AS CourseId,
                           c.coursename                        AS CourseName,
                           m.""Size""                          AS RawSize,
                           m.operation                         AS Operation,
                           m.difficulty                        AS RawDifficulty,
                           COALESCE(m.isactive = B'1', false)  AS IsActive,
                           (SELECT COUNT(*) FROM ken_answers a WHERE a.kmid = m.kmid)::int AS PlayCount
                    FROM ken_master m
                    LEFT JOIN courses c ON c.courseid = m.courseid
                    ORDER BY m.kmid DESC");

                var data = rows.Select(r =>
                {
                    var size = ParseSize(r.RawSize);
                    var diff = ParseDifficulty(r.RawDifficulty);
                    return new
                    {
                        r.KenId,
                        r.CourseId,
                        r.CourseName,
                        size,                                              // 3, 4, 5
                        sizeLabel = size == null ? "" : $"{size} x {size}", // "3 x 3"
                        r.Operation,
                        difficulty = diff,                                 // 1, 2, 3
                        difficultyLabel = DifficultyLabel(diff),           // Easy / Moderate / Hard
                        r.IsActive,
                        r.PlayCount
                    };
                });
                return Result(true, "OK", data);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load puzzles");
                return Result(false, "Failed to load puzzles.");
            }
        }

        // Grids of one puzzle, as n x n arrays
        [HttpGet]
        public async Task<IActionResult> Detail(int id)
        {
            try
            {
                await using var db = Db();

                var size = await db.ExecuteScalarAsync<string?>(
                    "SELECT \"Size\" FROM ken_master WHERE kmid = @id", new { id });
                var n = ParseSize(size);
                if (n == null) return Result(false, "Puzzle not found or its size is not 3, 4 or 5.");

                var t = (await db.QueryAsync<KenTRow>("SELECT t1 AS T1,t2 AS T2,t3 AS T3,t4 AS T4,t5 AS T5 FROM ken_target WHERE kmid=@id ORDER BY ktid", new { id })).ToList();
                var c = (await db.QueryAsync<KenCRow>("SELECT c1 AS C1,c2 AS C2,c3 AS C3,c4 AS C4,c5 AS C5 FROM ken_cage WHERE kmid=@id ORDER BY kcid", new { id })).ToList();
                var s = (await db.QueryAsync<KenSRow>("SELECT s1 AS S1,s2 AS S2,s3 AS S3,s4 AS S4,s5 AS S5 FROM ken_solution WHERE kmid=@id ORDER BY ksid", new { id })).ToList();

                string?[] T(int r) => r < t.Count ? new[] { t[r].T1, t[r].T2, t[r].T3, t[r].T4, t[r].T5 }.Take(n.Value).ToArray() : new string?[n.Value];
                string?[] C(int r) => r < c.Count ? new[] { c[r].C1, c[r].C2, c[r].C3, c[r].C4, c[r].C5 }.Take(n.Value).ToArray() : new string?[n.Value];
                int?[] S(int r) => r < s.Count ? new[] { s[r].S1, s[r].S2, s[r].S3, s[r].S4, s[r].S5 }.Take(n.Value).ToArray() : new int?[n.Value];

                var rows = Enumerable.Range(0, n.Value).ToList();
                return Result(true, "OK", new
                {
                    target = rows.Select(T),
                    cage = rows.Select(C),
                    solution = rows.Select(S)
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load puzzle {Id}", id);
                return Result(false, "Failed to load puzzle.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> Save([FromBody] KenSave req)
        {
            var operation = req.Operation?.Trim();

            if (req.CourseId <= 0) return Result(false, "Please select a course.");
            if (req.Size is < 3 or > 5) return Result(false, "Size must be 3, 4 or 5.");
            if (string.IsNullOrEmpty(operation) || !Operations.Contains(operation)) return Result(false, "Please select a valid operation.");
            if (req.Difficulty is < 1 or > 3) return Result(false, "Difficulty must be 1 (Easy), 2 (Moderate) or 3 (Hard).");

            int N = req.Size;
            var sizeText = N.ToString();              // saved as "3", "4" or "5"
            var diffText = req.Difficulty.ToString(); // saved as "1", "2" or "3"

            if (!Shape(req.Target, N) || !Shape(req.Cage, N) || !Shape(req.Solution, N))
                return Result(false, $"Target, cage and solution must each be {N} x {N}.");

            var tgt = new string[N, N];
            var cage = new string[N, N];
            var sol = new int[N, N];

            // ----- cage: every cell labelled, labels A-Z / 0-9 -----
            for (var r = 0; r < N; r++)
                for (var c = 0; c < N; c++)
                {
                    var lab = (req.Cage![r][c] ?? "").Trim().ToUpperInvariant();
                    if (lab.Length == 0) return Result(false, $"Cage: row {r + 1}, column {c + 1} is empty.");
                    if (!LabelRx.IsMatch(lab)) return Result(false, $"Cage: row {r + 1}, column {c + 1} must be 1-2 letters or digits.");
                    cage[r, c] = lab;
                    tgt[r, c] = NormTarget(req.Target![r][c]);
                }

            // ----- solution: a Latin square of 1..N -----
            for (var r = 0; r < N; r++)
                for (var c = 0; c < N; c++)
                {
                    var v = req.Solution![r][c];
                    if (v == null) return Result(false, $"Solution: row {r + 1}, column {c + 1} is empty.");
                    if (v < 1 || v > N) return Result(false, $"Solution values must be between 1 and {N}.");
                    sol[r, c] = v.Value;
                }
            for (var i = 0; i < N; i++)
            {
                var rowSet = new HashSet<int>(); var colSet = new HashSet<int>();
                for (var j = 0; j < N; j++) { rowSet.Add(sol[i, j]); colSet.Add(sol[j, i]); }
                if (rowSet.Count != N) return Result(false, $"Solution: row {i + 1} must contain each number 1-{N} once.");
                if (colSet.Count != N) return Result(false, $"Solution: column {i + 1} must contain each number 1-{N} once.");
            }

            // ----- cages: contiguous, target only on the first cell, operator allowed -----
            var allowed = new HashSet<char>();
            foreach (var ch in operation) allowed.Add(ch == '*' ? 'x' : ch);

            var groups = new Dictionary<string, List<(int r, int c)>>();
            for (var r = 0; r < N; r++)
                for (var c = 0; c < N; c++)
                {
                    if (!groups.TryGetValue(cage[r, c], out var list)) groups[cage[r, c]] = list = new();
                    list.Add((r, c));   // row-major order, so list[0] is the first cell
                }

            foreach (var (label, cells) in groups)
            {
                var seen = new HashSet<(int, int)> { cells[0] };
                var queue = new Queue<(int r, int c)>(); queue.Enqueue(cells[0]);
                while (queue.Count > 0)
                {
                    var (cr, cc) = queue.Dequeue();
                    foreach (var (dr, dc) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                    {
                        var nx = (cr + dr, cc + dc);
                        if (cells.Contains(nx) && seen.Add(nx)) queue.Enqueue(nx);
                    }
                }
                if (seen.Count != cells.Count) return Result(false, $"Cage {label}: its cells must be connected.");

                var first = cells[0];
                var t = tgt[first.r, first.c];
                if (t.Length == 0) return Result(false, $"Cage {label}: the first cell (row {first.r + 1}, column {first.c + 1}) needs a target such as 9x or 3+.");
                var m = TargetRx.Match(t);
                if (!m.Success) return Result(false, $"Cage {label}: target \"{t}\" is not valid. Use a number and an operator, for example 9x, 3+, 1- or 2/.");

                var op = m.Groups[2].Value;
                if (cells.Count == 1 && op.Length > 0) return Result(false, $"Cage {label}: a single-cell cage takes just a number.");
                if (cells.Count > 1 && op.Length == 0) return Result(false, $"Cage {label}: add an operator to the target.");
                if (op.Length > 0 && !allowed.Contains(op[0])) return Result(false, $"Cage {label}: operator \"{op}\" is not part of the selected operation \"{operation}\".");

                foreach (var (r, c) in cells.Skip(1))
                    if (tgt[r, c].Length > 0)
                        return Result(false, $"Target: row {r + 1}, column {c + 1} must be empty. Only the first cell of cage {label} holds a target.");
            }

            try
            {
                await using var db = Db();
                await db.OpenAsync();

                if (await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM courses WHERE courseid = @CourseId", new { req.CourseId }) == 0)
                    return Result(false, "Selected course does not exist.");

                await using var tx = await db.BeginTransactionAsync();
                int kmid;

                if (req.KenId == 0)
                {
                    kmid = await db.ExecuteScalarAsync<int>($@"
                        INSERT INTO ken_master (courseid, ""Size"", operation, difficulty, isactive, iscreatedby)
                        VALUES (@CourseId, @sizeText, @operation, @diffText, {ActiveBit}, @uid)
                        RETURNING kmid",
                        new { req.CourseId, sizeText, operation, diffText, req.IsActive, uid = CurrentUserId() }, tx);
                }
                else
                {
                    kmid = req.KenId;
                    var n1 = await db.ExecuteAsync($@"
                        UPDATE ken_master
                           SET courseid = @CourseId, ""Size"" = @sizeText, operation = @operation,
                               difficulty = @diffText, isactive = {ActiveBit}
                         WHERE kmid = @kmid",
                        new { req.CourseId, sizeText, operation, diffText, req.IsActive, kmid }, tx);
                    if (n1 == 0) { await tx.RollbackAsync(); return Result(false, "Puzzle not found."); }

                    // Grids are rewritten as a whole
                    await db.ExecuteAsync("DELETE FROM ken_solution WHERE kmid = @kmid", new { kmid }, tx);
                    await db.ExecuteAsync("DELETE FROM ken_cage     WHERE kmid = @kmid", new { kmid }, tx);
                    await db.ExecuteAsync("DELETE FROM ken_target   WHERE kmid = @kmid", new { kmid }, tx);
                }

                string? Tv(int r, int c) => c < N ? (tgt[r, c].Length > 0 ? tgt[r, c] : null) : "0";
                string? Cv(int r, int c) => c < N ? cage[r, c] : "0";
                int? Sv(int r, int c) => c < N ? sol[r, c] : 0;
                for (var r = 0; r < N; r++)
                {
                    var ktid = await db.ExecuteScalarAsync<int>(@"
                        INSERT INTO ken_target (kmid, t1, t2, t3, t4, t5)
                        VALUES (@kmid, @t1, @t2, @t3, @t4, @t5) RETURNING ktid",
                        new { kmid, t1 = Tv(r, 0), t2 = Tv(r, 1), t3 = Tv(r, 2), t4 = Tv(r, 3), t5 = Tv(r, 4) }, tx);

                    await db.ExecuteAsync(@"
                        INSERT INTO ken_cage (ktid, kmid, c1, c2, c3, c4, c5)
                        VALUES (@ktid, @kmid, @c1, @c2, @c3, @c4, @c5)",
                        new { ktid, kmid, c1 = Cv(r, 0), c2 = Cv(r, 1), c3 = Cv(r, 2), c4 = Cv(r, 3), c5 = Cv(r, 4) }, tx);

                    await db.ExecuteAsync(@"
                        INSERT INTO ken_solution (kmid, s1, s2, s3, s4, s5)
                        VALUES (@kmid, @s1, @s2, @s3, @s4, @s5)",
                        new { kmid, s1 = Sv(r, 0), s2 = Sv(r, 1), s3 = Sv(r, 2), s4 = Sv(r, 3), s5 = Sv(r, 4) }, tx);
                }

                await tx.CommitAsync();
                return Result(true, req.KenId == 0 ? "Puzzle added." : "Puzzle updated.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save puzzle");
                return Result(false, "Failed to save puzzle.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> Delete([FromBody] KenIdRequest req)
        {
            try
            {
                await using var db = Db();

                var plays = await db.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM ken_answers WHERE kmid = @id", new { id = req.Id });
                if (plays > 0)
                    return Result(false, $"This puzzle has been played {plays} time(s) by students and cannot be deleted. Deactivate it instead.");

                await db.OpenAsync();
                await using var tx = await db.BeginTransactionAsync();

                await db.ExecuteAsync("DELETE FROM ken_solution WHERE kmid = @id", new { id = req.Id }, tx);
                await db.ExecuteAsync("DELETE FROM ken_cage     WHERE kmid = @id", new { id = req.Id }, tx);
                await db.ExecuteAsync("DELETE FROM ken_target   WHERE kmid = @id", new { id = req.Id }, tx);

                // Repeats the check atomically in case it was played a moment ago
                var n = await db.ExecuteAsync(@"
                    DELETE FROM ken_master m
                     WHERE m.kmid = @id
                       AND NOT EXISTS (SELECT 1 FROM ken_answers a WHERE a.kmid = m.kmid)",
                    new { id = req.Id }, tx);

                if (n == 0)
                {
                    await tx.RollbackAsync();
                    return Result(false, "Puzzle not found, or it was just played.");
                }

                await tx.CommitAsync();
                return Result(true, "Puzzle deleted.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete puzzle {Id}", req.Id);
                return Result(false, "Failed to delete puzzle.");
            }
        }
    }
}