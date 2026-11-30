using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace HemFoundation.Controllers
{
    public class ScrambleIdRequest { public int Id { get; set; } }
    public class ScrambleCourseDto { public int CourseId { get; set; } public string? CourseName { get; set; } }
    public class ScrambleUsageDto { public int Questions { get; set; } public int Masters { get; set; } public int Plays { get; set; } }
    public class ScrambleQRef { public int TopicId { get; set; } public string? Answer { get; set; } }

    public class ScrambleTopicSave
    {
        public int TopicId { get; set; }
        public string? TopicName { get; set; }
        public bool IsActive { get; set; } = true;
    }

    public class ScrambleQuestionSave
    {
        public int QuestionId { get; set; }
        public int TopicId { get; set; }
        public int? CourseId { get; set; }
        public string? ScrambleType { get; set; }
        public string? Question { get; set; }
        public string? Answer { get; set; }
        public string? JumbledWord { get; set; }
        public bool IsActive { get; set; } = true;
    }

    public class ScrambleMasterSave
    {
        public int MasterId { get; set; }
        public int QuestionId { get; set; }
        public string? ScrambleWord { get; set; }
        public string? UnscrambleWord { get; set; }
        public int NoOfShowLetter { get; set; }
        public int FirstIndex { get; set; }
        public int SecondIndex { get; set; }
        public int ThirdIndex { get; set; }
        public int FourthIndex { get; set; }
    }

    public class ScrambleTopicDto
    {
        public int TopicId { get; set; }
        public string? TopicName { get; set; }
        public bool IsActive { get; set; }
        public int QuestionCount { get; set; }
        public int MasterCount { get; set; }
        public int PlayCount { get; set; }
    }

    public class ScrambleQuestionDto
    {
        public int QuestionId { get; set; }
        public int TopicId { get; set; }
        public string? TopicName { get; set; }
        public int? CourseId { get; set; }
        public string? CourseName { get; set; }
        public string? ScrambleType { get; set; }
        public string? Question { get; set; }
        public string? Answer { get; set; }
        public string? JumbledWord { get; set; }
        public bool IsActive { get; set; }
        public int PlayCount { get; set; }
        public int MasterCount { get; set; }
    }

    public class ScrambleMasterDto
    {
        public int MasterId { get; set; }
        public int TopicId { get; set; }
        public string? TopicName { get; set; }
        public int QuestionId { get; set; }
        public string? QuestionText { get; set; }
        public string? QuestionAnswer { get; set; }
        public string? ScrambleWord { get; set; }
        public string? UnscrambleWord { get; set; }
        public int NoOfShowLetter { get; set; }
        public int FirstIndex { get; set; }
        public int SecondIndex { get; set; }
        public int ThirdIndex { get; set; }
        public int FourthIndex { get; set; }
        public int PlayCount { get; set; }
    }

    
    [AutoValidateAntiforgeryToken]
    public class ScrambleMasterController : Controller
    {
        private readonly IConfiguration _config;
        private readonly ILogger<ScrambleMasterController> _logger;

        private static readonly JsonSerializerOptions CamelJson =
            new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        private const string ActiveBit = "CASE WHEN @IsActive THEN B'1' ELSE B'0' END";

        public ScrambleMasterController(IConfiguration config, ILogger<ScrambleMasterController> logger)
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

        // Letters lower-cased and sorted: two words are anagrams if these match
        private static string Letters(string s) => new(s.ToLowerInvariant().OrderBy(c => c).ToArray());

        // True if every letter of `sub` can be taken from `full` (repeated letters are counted)
        private static bool IsSubsetOf(string sub, string full)
        {
            var pool = full.ToLowerInvariant().GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count());
            foreach (var c in sub.ToLowerInvariant())
            {
                if (!pool.TryGetValue(c, out var n) || n == 0) return false;
                pool[c] = n - 1;
            }
            return true;
        }

        private static string Shuffle(string w)
        {
            if (w.Length < 2) return w;
            var rnd = Random.Shared;
            var a = w.ToCharArray();
            for (var t = 0; t < 20; t++)
            {
                for (var i = a.Length - 1; i > 0; i--)
                {
                    var j = rnd.Next(i + 1);
                    (a[i], a[j]) = (a[j], a[i]);
                }
                var r = new string(a);
                if (!r.Equals(w, StringComparison.OrdinalIgnoreCase)) return r;
            }
            return w;
        }

        [HttpGet]
        public IActionResult Index() => View();

        [HttpGet]
        public async Task<IActionResult> Courses()
        {
            try
            {
                await using var db = Db();
                var rows = await db.QueryAsync<ScrambleCourseDto>(
                    "SELECT courseid AS CourseId, coursename AS CourseName FROM courses ORDER BY coursename");
                return Result(true, "OK", rows);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load courses");
                return Result(false, "Failed to load courses.");
            }
        }

        // =============== TOPICS ===============
        [HttpGet]
        public async Task<IActionResult> Topics()
        {
            try
            {
                await using var db = Db();
                var rows = await db.QueryAsync<ScrambleTopicDto>(@"
                    SELECT t.id                               AS TopicId,
                           t.scrambletopic                    AS TopicName,
                           COALESCE(t.isactive = B'1', false) AS IsActive,
                           (SELECT COUNT(*) FROM wj_scramblequestion q WHERE q.topicid = t.id)::int AS QuestionCount,
                           (SELECT COUNT(*) FROM wj_scramblemaster m WHERE m.topicid = t.id)::int   AS MasterCount,
                           (SELECT COUNT(*) FROM wj_scrambleanswer a
                             WHERE a.scrambletopicid = t.id
                                OR a.questionid IN (SELECT id FROM wj_scramblequestion WHERE topicid = t.id))::int AS PlayCount
                    FROM wj_scrambletopic t
                    ORDER BY t.scrambletopic");
                return Result(true, "OK", rows);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load topics");
                return Result(false, "Failed to load topics.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> SaveTopic([FromBody] ScrambleTopicSave req)
        {
            var name = req.TopicName?.Trim();
            if (string.IsNullOrEmpty(name)) return Result(false, "Topic name is required.");
            if (name.Length > 100) return Result(false, "Topic name must be 100 characters or fewer.");

            try
            {
                await using var db = Db();

                var dup = await db.ExecuteScalarAsync<int>(@"
                    SELECT COUNT(*) FROM wj_scrambletopic
                    WHERE lower(btrim(scrambletopic)) = lower(@name) AND id <> @id",
                    new { name, id = req.TopicId });
                if (dup > 0) return Result(false, "A topic with this name already exists.");

                if (req.TopicId == 0)
                {
                    await db.ExecuteAsync($@"
                        INSERT INTO wj_scrambletopic (scrambletopic, isactive, createdby, createdon)
                        VALUES (@name, {ActiveBit}, @uid, NOW())",
                        new { name, req.IsActive, uid = CurrentUserId() });
                    return Result(true, "Topic added.");
                }

                var n = await db.ExecuteAsync($@"
                    UPDATE wj_scrambletopic
                       SET scrambletopic = @name, isactive = {ActiveBit},
                           modifiedby = @uid, modifiedon = NOW()
                     WHERE id = @TopicId",
                    new { name, req.IsActive, req.TopicId, uid = CurrentUserId() });

                return n > 0 ? Result(true, "Topic updated.") : Result(false, "Topic not found.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save topic");
                return Result(false, "Failed to save topic.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> DeleteTopic([FromBody] ScrambleIdRequest req)
        {
            try
            {
                await using var db = Db();

                var u = await db.QuerySingleAsync<ScrambleUsageDto>(@"
                    SELECT (SELECT COUNT(*) FROM wj_scramblequestion WHERE topicid = @id)::int AS Questions,
                           (SELECT COUNT(*) FROM wj_scramblemaster   WHERE topicid = @id)::int AS Masters,
                           (SELECT COUNT(*) FROM wj_scrambleanswer a
                             WHERE a.scrambletopicid = @id
                                OR a.questionid IN (SELECT id FROM wj_scramblequestion WHERE topicid = @id))::int AS Plays",
                    new { id = req.Id });

                if (u.Plays > 0)
                    return Result(false, $"This topic has been played {u.Plays} time(s) by students and cannot be deleted. Deactivate it instead.");
                if (u.Questions > 0 || u.Masters > 0)
                    return Result(false, $"This topic is in use by {u.Questions} question(s) and {u.Masters} master entr(ies). Remove those first, or deactivate the topic.");

                // Repeats the checks atomically in case something was added a moment ago
                var n = await db.ExecuteAsync(@"
                    DELETE FROM wj_scrambletopic t
                     WHERE t.id = @id
                       AND NOT EXISTS (SELECT 1 FROM wj_scramblequestion q WHERE q.topicid = t.id)
                       AND NOT EXISTS (SELECT 1 FROM wj_scramblemaster   m WHERE m.topicid = t.id)
                       AND NOT EXISTS (SELECT 1 FROM wj_scrambleanswer   a WHERE a.scrambletopicid = t.id)",
                    new { id = req.Id });

                return n > 0 ? Result(true, "Topic deleted.") : Result(false, "Topic not found, or it was just put to use.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete topic {Id}", req.Id);
                return Result(false, "Failed to delete topic.");
            }
        }

        // =============== QUESTIONS ===============
        [HttpGet]
        public async Task<IActionResult> Questions()
        {
            try
            {
                await using var db = Db();
                var rows = await db.QueryAsync<ScrambleQuestionDto>(@"
                    SELECT q.id                               AS QuestionId,
                           q.topicid                          AS TopicId,
                           t.scrambletopic                    AS TopicName,
                           q.courseid                         AS CourseId,
                           c.coursename                       AS CourseName,
                           q.scrambletype                     AS ScrambleType,
                           q.question                         AS Question,
                           q.answer                           AS Answer,
                           q.jumbledword                      AS JumbledWord,
                           COALESCE(q.isactive = B'1', false) AS IsActive,
                           (SELECT COUNT(*) FROM wj_scrambleanswer a WHERE a.questionid = q.id)::int AS PlayCount,
                           (SELECT COUNT(*) FROM wj_scramblemaster m WHERE m.questionid = q.id)::int AS MasterCount
                    FROM wj_scramblequestion q
                    LEFT JOIN wj_scrambletopic t ON t.id = q.topicid
                    LEFT JOIN courses c          ON c.courseid = q.courseid
                    ORDER BY t.scrambletopic, q.id");
                return Result(true, "OK", rows);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load questions");
                return Result(false, "Failed to load questions.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> SaveQuestion([FromBody] ScrambleQuestionSave req)
        {
            var type = req.ScrambleType?.Trim();
            var question = req.Question?.Trim();
            var answer = req.Answer?.Trim();
            var jumbled = req.JumbledWord?.Trim();

            if (req.TopicId <= 0) return Result(false, "Please select a topic.");
            if (string.IsNullOrEmpty(type)) return Result(false, "Type is required.");
            if (type.Length > 20) return Result(false, "Type must be 20 characters or fewer.");
            if (string.IsNullOrEmpty(question)) return Result(false, "Question is required.");
            if (question.Length > 1024) return Result(false, "Question must be 1024 characters or fewer.");
            if (string.IsNullOrEmpty(answer)) return Result(false, "Answer is required.");
            if (answer.Length > 20) return Result(false, "Answer must be 20 characters or fewer.");

            // Blank jumbled word is generated from the answer
            if (string.IsNullOrEmpty(jumbled)) jumbled = Shuffle(answer);
            if (jumbled.Length > 20) return Result(false, "Jumbled word must be 20 characters or fewer.");
            if (Letters(jumbled) != Letters(answer))
                return Result(false, "Jumbled word must use exactly the same letters as the answer.");
            if (jumbled.Equals(answer, StringComparison.OrdinalIgnoreCase) && answer.Distinct().Count() > 1)
                return Result(false, "Jumbled word must be different from the answer.");

            try
            {
                await using var db = Db();

                if (await db.ExecuteScalarAsync<int>(
                        "SELECT COUNT(*) FROM wj_scrambletopic WHERE id = @TopicId", new { req.TopicId }) == 0)
                    return Result(false, "Selected topic does not exist.");

                if (req.CourseId is > 0 && await db.ExecuteScalarAsync<int>(
                        "SELECT COUNT(*) FROM courses WHERE courseid = @CourseId", new { req.CourseId }) == 0)
                    return Result(false, "Selected course does not exist.");

                int? courseId = req.CourseId is > 0 ? req.CourseId : null;

                var dup = await db.ExecuteScalarAsync<int>(@"
                    SELECT COUNT(*) FROM wj_scramblequestion
                    WHERE topicid = @TopicId
                      AND courseid IS NOT DISTINCT FROM @courseId
                      AND lower(btrim(question)) = lower(@question)
                      AND id <> @QuestionId",
                    new { req.TopicId, courseId, question, req.QuestionId });
                if (dup > 0) return Result(false, "This question already exists for the selected topic and course.");

                if (req.QuestionId == 0)
                {
                    await db.ExecuteAsync($@"
                        INSERT INTO wj_scramblequestion
                            (topicid, scrambletype, question, answer, jumbledword, isactive, createdby, createdon, courseid)
                        VALUES (@TopicId, @type, @question, @answer, @jumbled, {ActiveBit}, @uid, NOW(), @courseId)",
                        new { req.TopicId, type, question, answer, jumbled, req.IsActive, uid = CurrentUserId(), courseId });
                    return Result(true, "Question added.");
                }

                // Existing master words must still be buildable from the new answer
                var masterWords = await db.QueryAsync<string>(
                    "SELECT unscrambleword FROM wj_scramblemaster WHERE questionid = @QuestionId",
                    new { req.QuestionId });
                var bad = masterWords.FirstOrDefault(w => !string.IsNullOrWhiteSpace(w) && !IsSubsetOf(w.Trim(), answer));
                if (bad != null)
                    return Result(false, $"Master word \"{bad}\" uses letters that are not in the new answer. Update or delete that master entry first.");

                var n = await db.ExecuteAsync($@"
                    UPDATE wj_scramblequestion
                       SET topicid = @TopicId, scrambletype = @type, question = @question,
                           answer = @answer, jumbledword = @jumbled, isactive = {ActiveBit},
                           courseid = @courseId, modifiedby = @uid, modifiedon = NOW()
                     WHERE id = @QuestionId",
                    new { req.TopicId, type, question, answer, jumbled, req.IsActive, courseId, req.QuestionId, uid = CurrentUserId() });

                if (n == 0) return Result(false, "Question not found.");

                // Keep each master's topic in step with its question
                await db.ExecuteAsync(
                    "UPDATE wj_scramblemaster SET topicid = @TopicId WHERE questionid = @QuestionId AND topicid <> @TopicId",
                    new { req.TopicId, req.QuestionId });

                return Result(true, "Question updated.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save question");
                return Result(false, "Failed to save question.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> DeleteQuestion([FromBody] ScrambleIdRequest req)
        {
            try
            {
                await using var db = Db();

                var u = await db.QuerySingleAsync<ScrambleUsageDto>(@"
                    SELECT 0 AS Questions,
                           (SELECT COUNT(*) FROM wj_scramblemaster WHERE questionid = @id)::int AS Masters,
                           (SELECT COUNT(*) FROM wj_scrambleanswer WHERE questionid = @id)::int AS Plays",
                    new { id = req.Id });

                if (u.Plays > 0)
                    return Result(false, $"This question has been played {u.Plays} time(s) by students and cannot be deleted. Deactivate it instead.");
                if (u.Masters > 0)
                    return Result(false, $"This question has {u.Masters} master entr(ies). Delete those first, or deactivate the question.");

                var n = await db.ExecuteAsync(@"
                    DELETE FROM wj_scramblequestion q
                     WHERE q.id = @id
                       AND NOT EXISTS (SELECT 1 FROM wj_scrambleanswer a WHERE a.questionid = q.id)
                       AND NOT EXISTS (SELECT 1 FROM wj_scramblemaster m WHERE m.questionid = q.id)",
                    new { id = req.Id });

                return n > 0 ? Result(true, "Question deleted.") : Result(false, "Question not found, or it was just put to use.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete question {Id}", req.Id);
                return Result(false, "Failed to delete question.");
            }
        }

        // =============== MASTER (many per question, built from letters of the answer) ===============
        [HttpGet]
        public async Task<IActionResult> Masters()
        {
            try
            {
                await using var db = Db();
                var rows = await db.QueryAsync<ScrambleMasterDto>(@"
                    SELECT m.id AS MasterId, m.topicid AS TopicId, t.scrambletopic AS TopicName,
                           m.questionid AS QuestionId, q.question AS QuestionText, q.answer AS QuestionAnswer,
                           m.scrambleword AS ScrambleWord, m.unscrambleword AS UnscrambleWord,
                           m.noofshowletter AS NoOfShowLetter,
                           m.firstindex AS FirstIndex, m.secondindex AS SecondIndex,
                           m.thirdindex AS ThirdIndex, m.fourthindex AS FourthIndex,
                           (SELECT COUNT(*) FROM wj_scrambleanswer a WHERE a.questionid = m.questionid)::int AS PlayCount
                    FROM wj_scramblemaster m
                    LEFT JOIN wj_scrambletopic t    ON t.id = m.topicid
                    LEFT JOIN wj_scramblequestion q ON q.id = m.questionid
                    ORDER BY m.questionid DESC, m.id");
                return Result(true, "OK", rows);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load master entries");
                return Result(false, "Failed to load master entries.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> SaveMaster([FromBody] ScrambleMasterSave req)
        {
            var scramble = req.ScrambleWord?.Trim();
            var unscramble = req.UnscrambleWord?.Trim();

            if (req.QuestionId <= 0) return Result(false, "Please select a question.");
            if (string.IsNullOrEmpty(unscramble)) return Result(false, "Unscramble word is required.");
            if (string.IsNullOrEmpty(scramble)) return Result(false, "Scramble word is required.");
            if (scramble.Length > 20 || unscramble.Length > 20) return Result(false, "Words must be 20 characters or fewer.");
            if (scramble.Length != unscramble.Length || Letters(scramble) != Letters(unscramble))
                return Result(false, "Scramble word must use exactly the same letters as the unscramble word.");
            if (scramble.Equals(unscramble, StringComparison.OrdinalIgnoreCase) && unscramble.Distinct().Count() > 1)
                return Result(false, "Scramble word must be different from the unscramble word.");
            if (req.NoOfShowLetter is < 0 or > 4) return Result(false, "Number of shown letters must be between 0 and 4.");

            var idx = new[] { req.FirstIndex, req.SecondIndex, req.ThirdIndex, req.FourthIndex };
            var used = idx.Take(req.NoOfShowLetter).ToArray();
            if (used.Any(i => i < 0 || i > unscramble.Length))
                return Result(false, $"Letter positions must be between 0 and {unscramble.Length}.");
            if (used.Distinct().Count() != used.Length)
                return Result(false, "Letter positions must be different from each other.");

            try
            {
                await using var db = Db();

                var q = await db.QuerySingleOrDefaultAsync<ScrambleQRef>(
                    "SELECT topicid AS TopicId, answer AS Answer FROM wj_scramblequestion WHERE id = @id",
                    new { id = req.QuestionId });
                if (q == null) return Result(false, "Selected question does not exist.");

                // The master word is built from letters of the question's answer
                if (string.IsNullOrWhiteSpace(q.Answer) || !IsSubsetOf(unscramble, q.Answer.Trim()))
                    return Result(false, $"Unscramble word can only use letters from the question's answer \"{q.Answer}\".");

                // A question may have many master entries, but not the same word twice
                var dup = await db.ExecuteScalarAsync<int>(@"
                    SELECT COUNT(*) FROM wj_scramblemaster
                    WHERE questionid = @QuestionId
                      AND lower(btrim(unscrambleword)) = lower(@unscramble)
                      AND id <> @MasterId",
                    new { req.QuestionId, unscramble, req.MasterId });
                if (dup > 0) return Result(false, "This question already has a master entry with the same unscramble word.");

                var p = new
                {
                    req.MasterId,
                    req.QuestionId,
                    topicId = q.TopicId,
                    scramble,
                    unscramble,
                    show = req.NoOfShowLetter,
                    i1 = req.FirstIndex,
                    i2 = req.SecondIndex,
                    i3 = req.ThirdIndex,
                    i4 = req.FourthIndex,
                    uid = CurrentUserId()
                };

                if (req.MasterId == 0)
                {
                    await db.ExecuteAsync(@"
                        INSERT INTO wj_scramblemaster
                            (scrambleword, unscrambleword, noofshowletter, firstindex, secondindex, thirdindex, fourthindex,
                             createdby, createdon, topicid, questionid)
                        VALUES (@scramble, @unscramble, @show, @i1, @i2, @i3, @i4, @uid, NOW(), @topicId, @QuestionId)", p);
                    return Result(true, "Master entry added.");
                }

                var n = await db.ExecuteAsync(@"
                    UPDATE wj_scramblemaster
                       SET scrambleword = @scramble, unscrambleword = @unscramble, noofshowletter = @show,
                           firstindex = @i1, secondindex = @i2, thirdindex = @i3, fourthindex = @i4,
                           topicid = @topicId, questionid = @QuestionId,
                           modifiedby = @uid, modifiedon = NOW()
                     WHERE id = @MasterId", p);

                return n > 0 ? Result(true, "Master entry updated.") : Result(false, "Master entry not found.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save master entry");
                return Result(false, "Failed to save master entry.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> DeleteMaster([FromBody] ScrambleIdRequest req)
        {
            try
            {
                await using var db = Db();

                // wj_scrambleanswer stores only the question, so a played question locks all its masters
                var plays = await db.ExecuteScalarAsync<int>(@"
                    SELECT COUNT(*) FROM wj_scrambleanswer a
                      JOIN wj_scramblemaster m ON m.questionid = a.questionid
                     WHERE m.id = @id", new { id = req.Id });

                if (plays > 0)
                    return Result(false, $"This question has been played {plays} time(s) by students, so its master entries cannot be deleted. Edit it instead.");

                var n = await db.ExecuteAsync(@"
                    DELETE FROM wj_scramblemaster m
                     WHERE m.id = @id
                       AND NOT EXISTS (SELECT 1 FROM wj_scrambleanswer a WHERE a.questionid = m.questionid)",
                    new { id = req.Id });

                return n > 0 ? Result(true, "Master entry deleted.") : Result(false, "Master entry not found, or it was just played.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete master entry {Id}", req.Id);
                return Result(false, "Failed to delete master entry.");
            }
        }
    }
}