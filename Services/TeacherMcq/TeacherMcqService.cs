using System.Net;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;

namespace HemFoundation.Services.TeacherMcq
{
    /// <summary>
    /// Teacher MCQ tests. A teacher picks questions from the existing MCQ bank (questions /
    /// questionoption, grouped into sets by sub-topic) and/or writes new ones, then assigns the
    /// test to all students of a standard or to selected students. Students take it once; the
    /// score is kept as separate "Teacher MCQ points".
    /// Tables (new): Data/Scripts/RunOnce_TeacherMcq_2026_12_04.sql (hf_tmcq_*). The bank is only read.
    /// </summary>
    public class TeacherMcqService
    {
        private readonly string _cs;
        private static readonly TimeZoneInfo Ist = FindIst();

        public TeacherMcqService(IConfiguration configuration)
        {
            _cs = configuration.GetConnectionString("DefaultConnection") ?? "";
        }

        private static TimeZoneInfo FindIst()
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata"); }
            catch { try { return TimeZoneInfo.FindSystemTimeZoneById("India Standard Time"); } catch { return TimeZoneInfo.Utc; } }
        }

        public static DateTime NowIst() => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Ist);

        private NpgsqlConnection Open() => new(_cs);

        public class McqException : Exception { public McqException(string m) : base(m) { } }

        public const int MaxQuestions = 100;
        private const int MaxOptions = 6;

        // =====================================================================
        // Records
        // =====================================================================
        public class TeacherInfo
        {
            public int TeacherId { get; set; }
            public string Name { get; set; } = "";
            public int? InstituteId { get; set; }
            public string? InstituteName { get; set; }
            public string? Standard { get; set; }
        }

        /// <summary>A standard the teacher teaches; Division is set when the teacher is given one division only.</summary>
        public record ClassSlot(string Standard, string? Division);

        public class StudentInfo
        {
            public int StudentId { get; set; }
            public string Name { get; set; } = "";
            public int? InstituteId { get; set; }
            public string? Standard { get; set; }
            public string? Division { get; set; }
            public string? RollNo { get; set; }
        }

        public class BankSet
        {
            public int SetId { get; set; }
            public string SetName { get; set; } = "";
            public string? TopicName { get; set; }
            public string? CourseName { get; set; }
            public int QuestionCount { get; set; }
        }

        public class OptionDto
        {
            public int Id { get; set; }
            public string Text { get; set; } = "";
            public bool IsCorrect { get; set; }
        }

        public class QuestionDto
        {
            public int Id { get; set; }
            public string Text { get; set; } = "";
            public string? Explanation { get; set; }
            public int Marks { get; set; }
            public string Source { get; set; } = "custom";
            public List<OptionDto> Options { get; set; } = new();
        }

        public class AssignmentRow
        {
            public int Id { get; set; }
            public int TeacherId { get; set; }
            public string? TeacherName { get; set; }
            public int? InstituteId { get; set; }
            public string Standard { get; set; } = "";
            public string? Division { get; set; }
            public string Title { get; set; } = "";
            public string? Instructions { get; set; }
            public string TargetMode { get; set; } = "standard";
            public DateTime? DueDate { get; set; }
            public bool ShowAnswers { get; set; }
            public bool IsActive { get; set; }
            public DateTime CreatedDate { get; set; }
            public int QuestionCount { get; set; }
            public int TotalMarks { get; set; }
            public int BankCount { get; set; }
            public int CustomCount { get; set; }
            // teacher list
            public int AssignedCount { get; set; }
            public int SubmittedCount { get; set; }
            public decimal? AvgScore { get; set; }
            // student list
            public int? Score { get; set; }
            public int? CorrectCount { get; set; }
            public DateTime? SubmittedDate { get; set; }
        }

        public class ResultRow
        {
            public int StudentId { get; set; }
            public string Name { get; set; } = "";
            public string? RollNo { get; set; }
            public string? Division { get; set; }
            public int? Score { get; set; }
            public int? TotalMarks { get; set; }
            public int? CorrectCount { get; set; }
            public DateTime? SubmittedDate { get; set; }
        }

        public class PointsRow
        {
            public int StudentId { get; set; }
            public string Name { get; set; } = "";
            public string? RollNo { get; set; }
            public string? Standard { get; set; }
            public string? Division { get; set; }
            public int Tests { get; set; }
            public int Points { get; set; }
            public int MaxPoints { get; set; }
        }

        public class NewQuestion
        {
            public string? Text { get; set; }
            public string? Explanation { get; set; }
            public List<string?>? Options { get; set; }
            public int CorrectIndex { get; set; } = -1;
            public int? Marks { get; set; }
        }

        public class NewAssignment
        {
            public string? Title { get; set; }
            public string? Instructions { get; set; }
            public string? Standard { get; set; }
            public string? Division { get; set; }
            public string? TargetMode { get; set; }
            public List<int>? StudentIds { get; set; }
            public DateTime? DueDate { get; set; }
            public bool ShowAnswers { get; set; } = true;
            public int? MarksPerQuestion { get; set; }
            public List<int>? BankQuestionIds { get; set; }
            public List<NewQuestion>? CustomQuestions { get; set; }
        }

        public class AnswerIn
        {
            public int QuestionId { get; set; }
            public int? OptionId { get; set; }
        }

        // =====================================================================
        // Set-up and who is calling
        // =====================================================================
        public async Task<bool> TablesExistAsync()
        {
            await using var db = Open();
            return await db.ExecuteScalarAsync<bool>(
                "SELECT to_regclass('public.hf_tmcq_answer') IS NOT NULL AND to_regclass('public.hf_tmcq_assignment') IS NOT NULL");
        }

        public async Task<TeacherInfo?> TeacherAsync(int teacherId)
        {
            if (teacherId <= 0) return null;
            await using var db = Open();
            return await db.QueryFirstOrDefaultAsync<TeacherInfo>(@"
                SELECT teacherid AS TeacherId,
                       trim(coalesce(firstname,'') || ' ' || coalesce(lastname,'')) AS Name,
                       instituteid AS InstituteId, institutename AS InstituteName, standard AS Standard
                FROM view_hf_teacher_details WHERE teacherid = @teacherId LIMIT 1", new { teacherId });
        }

        public async Task<StudentInfo?> StudentAsync(int studentId)
        {
            if (studentId <= 0) return null;
            await using var db = Open();
            return await db.QueryFirstOrDefaultAsync<StudentInfo>(@"
                SELECT studentid AS StudentId,
                       trim(coalesce(firstname,'') || ' ' || coalesce(lastname,'')) AS Name,
                       instituteid AS InstituteId, trim(standard) AS Standard, nullif(trim(division),'') AS Division,
                       rollno AS RollNo
                FROM hf_view_studentsdetails WHERE studentid = @studentId LIMIT 1", new { studentId });
        }

        /// <summary>"8, 9-A" → [8 (all divisions), 9 (division A)]. Same format the teacher dashboard counts with.</summary>
        public static List<ClassSlot> ParseStandards(string? raw)
        {
            var list = new List<ClassSlot>();
            if (string.IsNullOrWhiteSpace(raw)) return list;
            foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int dash = part.IndexOf('-');
                var slot = dash > 0
                    ? new ClassSlot(part[..dash].Trim(), part[(dash + 1)..].Trim() is { Length: > 0 } d ? d : null)
                    : new ClassSlot(part, null);
                if (!list.Contains(slot)) list.Add(slot);
            }
            return list;
        }

        /// <summary>Standards (with their divisions) the teacher can assign to.</summary>
        public async Task<List<object>> ClassesAsync(TeacherInfo t)
        {
            await using var db = Open();
            var rows = (await db.QueryAsync<(string Standard, string? Division, int Students)>(@"
                SELECT trim(standard) AS Standard, nullif(trim(division),'') AS Division, count(*)::int AS Students
                FROM hf_view_studentsdetails
                WHERE instituteid = @inst AND coalesce(standard,'') <> '' AND coalesce(isactive, true)
                GROUP BY 1, 2", new { inst = t.InstituteId ?? -1 })).ToList();

            var slots = ParseStandards(t.Standard);
            var stds = slots.Count > 0
                ? slots.Select(s => s.Standard).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : rows.Select(r => r.Standard).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            return stds
                .OrderBy(s => int.TryParse(new string(s.TakeWhile(char.IsDigit).ToArray()), out var n) ? n : 999).ThenBy(s => s)
                .Select(std =>
                {
                    bool allDivs = slots.Count == 0 || slots.Any(s => Same(s.Standard, std) && s.Division == null);
                    var allowed = slots.Where(s => Same(s.Standard, std) && s.Division != null).Select(s => s.Division!).ToList();
                    var divs = rows.Where(r => Same(r.Standard, std) && r.Division != null && (allDivs || allowed.Any(a => Same(a, r.Division))))
                                   .Select(r => new { division = r.Division, students = r.Students })
                                   .OrderBy(d => d.division).ToList<object>();
                    if (!allDivs)  // divisions given to the teacher that have no students yet
                        foreach (var a in allowed.Where(a => !rows.Any(r => Same(r.Standard, std) && Same(r.Division, a))))
                            divs.Add(new { division = a, students = 0 });
                    int students = rows.Where(r => Same(r.Standard, std) && (allDivs || allowed.Any(a => Same(a, r.Division)))).Sum(r => r.Students);
                    return (object)new { standard = std, allDivisions = allDivs, divisions = divs, students };
                }).ToList();
        }

        private static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>Is this standard/division one the teacher teaches? (no standards on the profile = any in the school)</summary>
        private static bool CanTeach(TeacherInfo t, string std, string? div)
        {
            var slots = ParseStandards(t.Standard);
            if (slots.Count == 0) return true;
            if (slots.Any(s => Same(s.Standard, std) && s.Division == null)) return true;
            return div != null && slots.Any(s => Same(s.Standard, std) && Same(s.Division, div));
        }

        // =====================================================================
        // Question bank (read only)
        // =====================================================================
        // bit / bit varying / boolean all read correctly through ::text
        private const string NotDeleted = "coalesce(q.isdeleted::text,'0') NOT IN ('1','true')";
        private const string English = "coalesce(q.languageid, 0) < 2";

        public async Task<List<BankSet>> BankSetsAsync(string? search)
        {
            await using var db = Open();
            string s = (search ?? "").Trim();
            return (await db.QueryAsync<BankSet>($@"
                SELECT q.subtopicid AS SetId,
                       coalesce(nullif(trim(st.topicname),''), 'Set ' || q.subtopicid) AS SetName,
                       pt.topicname AS TopicName,
                       c.coursename AS CourseName,
                       count(DISTINCT q.questionid)::int AS QuestionCount
                FROM questions q
                LEFT JOIN topics st  ON st.topicid = q.subtopicid
                LEFT JOIN topics pt  ON pt.topicid = coalesce(st.parenttopicid, q.topicid)
                LEFT JOIN courses c  ON c.courseid = coalesce(st.courseid, q.courseid)
                WHERE q.subtopicid IS NOT NULL AND {NotDeleted} AND {English}
                  AND EXISTS (SELECT 1 FROM questionoption o WHERE o.questionid = q.questionid AND coalesce(trim(o.""Options""),'') <> '')
                  AND (@s = '' OR st.topicname ILIKE @like OR pt.topicname ILIKE @like OR c.coursename ILIKE @like)
                GROUP BY q.subtopicid, st.topicname, pt.topicname, c.coursename
                ORDER BY c.coursename NULLS LAST, pt.topicname NULLS LAST, 2
                LIMIT 300", new { s, like = "%" + s + "%" })).ToList();
        }

        public async Task<List<QuestionDto>> BankQuestionsAsync(int setId)
        {
            await using var db = Open();
            var ids = (await db.QueryAsync<int>($@"
                SELECT q.questionid FROM questions q
                WHERE q.subtopicid = @setId AND {NotDeleted} AND {English}
                ORDER BY q.questionid", new { setId })).ToList();
            return await LoadBankAsync(db, ids);
        }

        private static async Task<List<QuestionDto>> LoadBankAsync(NpgsqlConnection db, List<int> ids)
        {
            if (ids.Count == 0) return new();
            var qs = (await db.QueryAsync<(int Id, string Text, string? Expl, int? Marks)>($@"
                SELECT q.questionid, q.questionname, q.answerdescription, q.marks FROM questions q
                WHERE q.questionid = ANY(@ids) AND {NotDeleted}", new { ids = ids.ToArray() })).ToList();
            var opts = (await db.QueryAsync<(int Id, int QuestionId, string Text, string? Correct)>(@"
                SELECT optionid, questionid, ""Options"", isanswer::text FROM questionoption
                WHERE questionid = ANY(@ids) AND coalesce(trim(""Options""),'') <> ''
                ORDER BY optionid", new { ids = ids.ToArray() })).ToList();

            var byId = qs.ToDictionary(q => q.Id);
            var result = new List<QuestionDto>();
            foreach (int id in ids)          // keep the caller's order
            {
                if (!byId.TryGetValue(id, out var q)) continue;
                var o = opts.Where(x => x.QuestionId == id).Select(x => new OptionDto
                {
                    Id = x.Id,
                    Text = PlainText(x.Text),
                    IsCorrect = x.Correct is "1" or "true"
                }).Where(x => x.Text.Length > 0).ToList();
                if (o.Count < 2 || !o.Any(x => x.IsCorrect)) continue;   // not usable as an MCQ
                result.Add(new QuestionDto
                {
                    Id = id,
                    Text = PlainText(q.Text),
                    Explanation = string.IsNullOrWhiteSpace(q.Expl) ? null : PlainText(q.Expl),
                    Marks = 1,
                    Source = "bank",
                    Options = o
                });
            }
            return result;
        }

        /// <summary>Bank text can hold editor HTML; tests show plain text.</summary>
        private static string PlainText(string? html)
        {
            if (string.IsNullOrWhiteSpace(html)) return "";
            string s = Regex.Replace(html, @"<\s*(br|/p|/div|/li)\s*/?>", "\n", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, "<[^>]+>", "");
            s = WebUtility.HtmlDecode(s).Replace(' ', ' ');
            s = Regex.Replace(s, @"[ \t]+", " ");
            s = Regex.Replace(s, @"\s*\n\s*", "\n");
            return s.Trim();
        }

        // =====================================================================
        // Students of a class
        // =====================================================================
        public async Task<List<StudentInfo>> ClassStudentsAsync(TeacherInfo t, string std, string? div)
        {
            await using var db = Open();
            return (await db.QueryAsync<StudentInfo>(@"
                SELECT studentid AS StudentId,
                       trim(coalesce(firstname,'') || ' ' || coalesce(lastname,'')) AS Name,
                       instituteid AS InstituteId, trim(standard) AS Standard, nullif(trim(division),'') AS Division,
                       rollno AS RollNo
                FROM hf_view_studentsdetails
                WHERE instituteid = @inst AND lower(trim(standard)) = lower(@std)
                  AND (@div IS NULL OR lower(trim(division)) = lower(@div))
                  AND coalesce(isactive, true)
                ORDER BY nullif(trim(division),'') NULLS FIRST,
                         CASE WHEN rollno ~ '^\d{1,9}$' THEN rollno::int END NULLS LAST, 2",
                new { inst = t.InstituteId ?? -1, std = std.Trim(), div = string.IsNullOrWhiteSpace(div) ? null : div.Trim() })).ToList();
        }

        // =====================================================================
        // Teacher: create and manage tests
        // =====================================================================
        /// <summary>Creates the test. Returns its id and the students it went to (for their notification).</summary>
        public async Task<(int Id, List<int> StudentIds)> CreateAsync(TeacherInfo t, NewAssignment m)
        {
            string title = (m.Title ?? "").Trim();
            if (title.Length == 0) throw new McqException("Please give the test a title.");
            if (title.Length > 200) throw new McqException("The title is too long (200 characters at most).");
            string instructions = (m.Instructions ?? "").Trim();
            if (instructions.Length > 2000) throw new McqException("Instructions are too long (2000 characters at most).");

            string std = (m.Standard ?? "").Trim();
            string? div = string.IsNullOrWhiteSpace(m.Division) ? null : m.Division.Trim();
            if (std.Length == 0) throw new McqException("Please choose a standard.");
            if (t.InstituteId == null) throw new McqException("Your teacher profile is not linked to a school.");
            if (!CanTeach(t, std, div))
                throw new McqException(div == null && ParseStandards(t.Standard).Any(s => Same(s.Standard, std))
                    ? "You teach only some divisions of this standard. Please choose a division."
                    : "You can assign tests only to the standards you teach.");

            string mode = (m.TargetMode ?? "standard").Trim().ToLowerInvariant();
            if (mode is not ("standard" or "selected")) throw new McqException("Choose who gets this test.");

            int perQ = Math.Clamp(m.MarksPerQuestion ?? 1, 1, 10);
            DateTime? due = null;
            if (m.DueDate.HasValue)
            {
                due = m.DueDate.Value.Date.AddDays(1).AddSeconds(-1);   // until the end of that day (IST)
                if (due < NowIst()) throw new McqException("The last date cannot be in the past.");
            }

            await using var db = Open();
            await db.OpenAsync();

            // the students this test goes to
            var classStudents = await ClassStudentsAsync(t, std, div);
            var picked = new List<int>();
            if (mode == "selected")
            {
                var allowed = classStudents.Select(s => s.StudentId).ToHashSet();
                picked = (m.StudentIds ?? new()).Distinct().ToList();
                if (picked.Count == 0) throw new McqException("Please select at least one student.");
                if (picked.Any(id => !allowed.Contains(id))) throw new McqException("Some selected students are not in this class.");
            }
            else if (classStudents.Count == 0)
                throw new McqException("There are no students in this class yet.");

            // questions: from the bank (copied) and new ones
            var bankIds = (m.BankQuestionIds ?? new()).Distinct().ToList();
            var bank = await LoadBankAsync(db, bankIds);
            if (bank.Count < bankIds.Count) throw new McqException("Some picked bank questions are no longer available. Please pick them again.");

            var custom = new List<QuestionDto>();
            int n = 0;
            foreach (var c in m.CustomQuestions ?? new())
            {
                n++;
                string text = (c.Text ?? "").Trim();
                var opts = (c.Options ?? new()).Select(o => (o ?? "").Trim()).ToList();
                if (text.Length == 0) throw new McqException($"New question {n}: please type the question.");
                if (text.Length > 2000) throw new McqException($"New question {n}: the question is too long.");
                if (opts.Count < 2 || opts.Count > MaxOptions) throw new McqException($"New question {n}: give 2 to {MaxOptions} options.");
                if (opts.Any(o => o.Length == 0)) throw new McqException($"New question {n}: an option is empty.");
                if (opts.Any(o => o.Length > 500)) throw new McqException($"New question {n}: an option is too long.");
                if (opts.Distinct(StringComparer.OrdinalIgnoreCase).Count() != opts.Count) throw new McqException($"New question {n}: two options are the same.");
                if (c.CorrectIndex < 0 || c.CorrectIndex >= opts.Count) throw new McqException($"New question {n}: mark the correct answer.");
                custom.Add(new QuestionDto
                {
                    Text = text,
                    Explanation = string.IsNullOrWhiteSpace(c.Explanation) ? null : c.Explanation.Trim(),
                    Marks = Math.Clamp(c.Marks ?? perQ, 1, 10),
                    Source = "custom",
                    Options = opts.Select((o, i) => new OptionDto { Text = o, IsCorrect = i == c.CorrectIndex }).ToList()
                });
            }

            int total = bank.Count + custom.Count;
            if (total == 0) throw new McqException("Add at least one question.");
            if (total > MaxQuestions) throw new McqException($"A test can have {MaxQuestions} questions at most.");

            await using var tx = await db.BeginTransactionAsync();
            var now = NowIst();
            int id = await db.ExecuteScalarAsync<int>(@"
                INSERT INTO hf_tmcq_assignment (teacher_id, institute_id, standard, division, title, instructions,
                                                target_mode, due_date, show_answers, is_active, created_date)
                VALUES (@TeacherId, @InstituteId, @std, @div, @title, @instructions, @mode, @due, @show, true, @now)
                RETURNING id",
                new { t.TeacherId, t.InstituteId, std, div, title, instructions = instructions.Length == 0 ? null : instructions, mode, due, show = m.ShowAnswers, now }, tx);

            int order = 0;
            foreach (var q in bank.Select(b => { b.Marks = perQ; return b; }).Concat(custom))
            {
                int qid = await db.ExecuteScalarAsync<int>(@"
                    INSERT INTO hf_tmcq_question (assignment_id, source, source_question_id, question_text, explanation, marks, display_order, created_date)
                    VALUES (@id, @Source, @src, @Text, @Explanation, @Marks, @order, @now) RETURNING id",
                    new { id, q.Source, src = q.Source == "bank" ? q.Id : (int?)null, q.Text, q.Explanation, q.Marks, order = ++order, now }, tx);
                int oo = 0;
                foreach (var o in q.Options)
                    await db.ExecuteAsync(@"INSERT INTO hf_tmcq_option (question_id, option_text, is_correct, display_order)
                                            VALUES (@qid, @Text, @IsCorrect, @oo)", new { qid, o.Text, o.IsCorrect, oo = ++oo }, tx);
            }

            foreach (int sid in picked)
                await db.ExecuteAsync("INSERT INTO hf_tmcq_target (assignment_id, student_id) VALUES (@id, @sid) ON CONFLICT DO NOTHING", new { id, sid }, tx);

            await tx.CommitAsync();
            return (id, mode == "selected" ? picked : classStudents.Select(x => x.StudentId).ToList());
        }

        /// <summary>Students a test is meant for (whole class now, or the selected ones). SQL with @aid.</summary>
        private const string AssignedStudentsSql = @"
            SELECT s.studentid, s.firstname, s.lastname, s.rollno, s.division
            FROM hf_tmcq_assignment a
            JOIN hf_view_studentsdetails s
              ON a.target_mode = 'standard' AND s.instituteid = a.institute_id
             AND lower(trim(s.standard)) = lower(trim(a.standard))
             AND (a.division IS NULL OR lower(trim(s.division)) = lower(trim(a.division)))
             AND coalesce(s.isactive, true)
            WHERE a.id = @aid
            UNION
            SELECT s.studentid, s.firstname, s.lastname, s.rollno, s.division
            FROM hf_tmcq_target t JOIN hf_view_studentsdetails s ON s.studentid = t.student_id
            WHERE t.assignment_id = @aid";

        public async Task<List<AssignmentRow>> TeacherAssignmentsAsync(int teacherId)
        {
            await using var db = Open();
            var list = (await db.QueryAsync<AssignmentRow>(@"
                SELECT a.id, a.teacher_id AS TeacherId, a.institute_id AS InstituteId, a.standard, a.division, a.title,
                       a.instructions, a.target_mode AS TargetMode, a.due_date AS DueDate, a.show_answers AS ShowAnswers,
                       a.is_active AS IsActive, a.created_date AS CreatedDate,
                       (SELECT count(*) FROM hf_tmcq_question q WHERE q.assignment_id = a.id)::int AS QuestionCount,
                       (SELECT coalesce(sum(q.marks),0) FROM hf_tmcq_question q WHERE q.assignment_id = a.id)::int AS TotalMarks,
                       (SELECT count(*) FROM hf_tmcq_question q WHERE q.assignment_id = a.id AND q.source = 'bank')::int AS BankCount,
                       (SELECT count(*) FROM hf_tmcq_question q WHERE q.assignment_id = a.id AND q.source = 'custom')::int AS CustomCount,
                       (SELECT count(*) FROM hf_tmcq_attempt x WHERE x.assignment_id = a.id)::int AS SubmittedCount,
                       (SELECT round(avg(x.score), 1) FROM hf_tmcq_attempt x WHERE x.assignment_id = a.id) AS AvgScore
                FROM hf_tmcq_assignment a
                WHERE a.teacher_id = @teacherId
                ORDER BY a.is_active DESC, a.created_date DESC, a.id DESC", new { teacherId })).ToList();

            foreach (var a in list)   // class size changes over time, so count it now
                a.AssignedCount = await db.ExecuteScalarAsync<int>(
                    $"SELECT count(*)::int FROM ({AssignedStudentsSql}) z", new { aid = a.Id });
            return list;
        }

        public async Task<AssignmentRow?> AssignmentAsync(int id)
        {
            await using var db = Open();
            return await db.QueryFirstOrDefaultAsync<AssignmentRow>(@"
                SELECT a.id, a.teacher_id AS TeacherId, a.institute_id AS InstituteId, a.standard, a.division, a.title,
                       a.instructions, a.target_mode AS TargetMode, a.due_date AS DueDate, a.show_answers AS ShowAnswers,
                       a.is_active AS IsActive, a.created_date AS CreatedDate,
                       trim(coalesce(t.firstname,'') || ' ' || coalesce(t.lastname,'')) AS TeacherName,
                       (SELECT count(*) FROM hf_tmcq_question q WHERE q.assignment_id = a.id)::int AS QuestionCount,
                       (SELECT coalesce(sum(q.marks),0) FROM hf_tmcq_question q WHERE q.assignment_id = a.id)::int AS TotalMarks
                FROM hf_tmcq_assignment a
                LEFT JOIN view_hf_teacher_details t ON t.teacherid = a.teacher_id
                WHERE a.id = @id", new { id });
        }

        public async Task<List<QuestionDto>> QuestionsAsync(int assignmentId, bool withAnswers)
        {
            await using var db = Open();
            var qs = (await db.QueryAsync<QuestionDto>(@"
                SELECT id, question_text AS Text, explanation, marks, source
                FROM hf_tmcq_question WHERE assignment_id = @assignmentId ORDER BY display_order, id", new { assignmentId })).ToList();
            var opts = (await db.QueryAsync<(int Id, int QuestionId, string Text, bool IsCorrect)>(@"
                SELECT o.id, o.question_id, o.option_text, o.is_correct
                FROM hf_tmcq_option o JOIN hf_tmcq_question q ON q.id = o.question_id
                WHERE q.assignment_id = @assignmentId ORDER BY o.display_order, o.id", new { assignmentId })).ToList();
            foreach (var q in qs)
            {
                q.Options = opts.Where(o => o.QuestionId == q.Id)
                                .Select(o => new OptionDto { Id = o.Id, Text = o.Text, IsCorrect = withAnswers && o.IsCorrect }).ToList();
                if (!withAnswers) q.Explanation = null;
            }
            return qs;
        }

        public async Task<List<ResultRow>> ResultsAsync(int assignmentId)
        {
            await using var db = Open();
            return (await db.QueryAsync<ResultRow>($@"
                WITH s AS ({AssignedStudentsSql}
                           UNION
                           SELECT v.studentid, v.firstname, v.lastname, v.rollno, v.division
                           FROM hf_tmcq_attempt x JOIN hf_view_studentsdetails v ON v.studentid = x.student_id
                           WHERE x.assignment_id = @aid)
                SELECT s.studentid AS StudentId, trim(coalesce(s.firstname,'') || ' ' || coalesce(s.lastname,'')) AS Name,
                       s.rollno AS RollNo, nullif(trim(s.division),'') AS Division,
                       x.score, x.total_marks AS TotalMarks, x.correct_count AS CorrectCount, x.submitted_date AS SubmittedDate
                FROM s LEFT JOIN hf_tmcq_attempt x ON x.assignment_id = @aid AND x.student_id = s.studentid
                ORDER BY (x.id IS NULL), x.score DESC NULLS LAST,
                         CASE WHEN s.rollno ~ '^\d{1,9}$' THEN s.rollno::int END NULLS LAST, 2",
                new { aid = assignmentId })).ToList();
        }

        public async Task SetActiveAsync(int assignmentId, bool active)
        {
            await using var db = Open();
            await db.ExecuteAsync("UPDATE hf_tmcq_assignment SET is_active = @active, modified_date = @now WHERE id = @assignmentId",
                new { assignmentId, active, now = NowIst() });
        }

        /// <summary>Teacher MCQ points of each student, over this teacher's tests.</summary>
        public async Task<List<PointsRow>> TeacherPointsAsync(int teacherId)
        {
            await using var db = Open();
            return (await db.QueryAsync<PointsRow>(@"
                SELECT x.student_id AS StudentId,
                       coalesce(nullif(trim(coalesce(s.firstname,'') || ' ' || coalesce(s.lastname,'')),''), 'Student ' || x.student_id) AS Name,
                       s.rollno AS RollNo, trim(s.standard) AS Standard, nullif(trim(s.division),'') AS Division,
                       count(*)::int AS Tests, sum(x.score)::int AS Points, sum(x.total_marks)::int AS MaxPoints
                FROM hf_tmcq_attempt x
                JOIN hf_tmcq_assignment a ON a.id = x.assignment_id AND a.teacher_id = @teacherId
                LEFT JOIN hf_view_studentsdetails s ON s.studentid = x.student_id
                GROUP BY x.student_id, s.firstname, s.lastname, s.rollno, s.standard, s.division
                ORDER BY Points DESC, Name", new { teacherId })).ToList();
        }

        // =====================================================================
        // Student
        // =====================================================================
        /// <summary>Tests given to this student (open ones, plus any they already took).</summary>
        public async Task<List<AssignmentRow>> StudentAssignmentsAsync(StudentInfo s)
        {
            await using var db = Open();
            return (await db.QueryAsync<AssignmentRow>(@"
                SELECT a.id, a.teacher_id AS TeacherId, a.standard, a.division, a.title, a.instructions,
                       a.target_mode AS TargetMode, a.due_date AS DueDate, a.show_answers AS ShowAnswers,
                       a.is_active AS IsActive, a.created_date AS CreatedDate,
                       trim(coalesce(t.firstname,'') || ' ' || coalesce(t.lastname,'')) AS TeacherName,
                       (SELECT count(*) FROM hf_tmcq_question q WHERE q.assignment_id = a.id)::int AS QuestionCount,
                       (SELECT coalesce(sum(q.marks),0) FROM hf_tmcq_question q WHERE q.assignment_id = a.id)::int AS TotalMarks,
                       x.score, x.correct_count AS CorrectCount, x.submitted_date AS SubmittedDate
                FROM hf_tmcq_assignment a
                LEFT JOIN view_hf_teacher_details t ON t.teacherid = a.teacher_id
                LEFT JOIN hf_tmcq_attempt x ON x.assignment_id = a.id AND x.student_id = @sid
                WHERE x.id IS NOT NULL
                   OR (a.is_active AND (
                        (a.target_mode = 'standard' AND a.institute_id = @inst
                         AND lower(trim(a.standard)) = lower(@std)
                         AND (a.division IS NULL OR lower(trim(a.division)) = lower(@div)))
                     OR (a.target_mode = 'selected' AND EXISTS
                         (SELECT 1 FROM hf_tmcq_target g WHERE g.assignment_id = a.id AND g.student_id = @sid))))
                ORDER BY (x.id IS NOT NULL), a.due_date NULLS LAST, a.created_date DESC",
                new { sid = s.StudentId, inst = s.InstituteId ?? -1, std = s.Standard ?? "", div = s.Division ?? "" })).ToList();
        }

        public async Task<(int Points, int MaxPoints, int Tests)> StudentPointsAsync(int studentId)
        {
            await using var db = Open();
            return await db.QueryFirstAsync<(int, int, int)>(@"
                SELECT coalesce(sum(score),0)::int, coalesce(sum(total_marks),0)::int, count(*)::int
                FROM hf_tmcq_attempt WHERE student_id = @studentId", new { studentId });
        }

        public async Task<Dictionary<int, AnswerIn>> StudentAnswersAsync(int assignmentId, int studentId)
        {
            await using var db = Open();
            var rows = await db.QueryAsync<AnswerIn>(@"
                SELECT n.question_id AS QuestionId, n.selected_option_id AS OptionId
                FROM hf_tmcq_answer n JOIN hf_tmcq_attempt x ON x.id = n.attempt_id
                WHERE x.assignment_id = @assignmentId AND x.student_id = @studentId", new { assignmentId, studentId });
            return rows.ToDictionary(r => r.QuestionId);
        }

        /// <summary>Score on the server and save. One attempt per student.</summary>
        public async Task<(int Score, int Total, int Correct, int Count)> SubmitAsync(int assignmentId, int studentId, List<AnswerIn> answers, DateTime? startedAt)
        {
            var qs = await QuestionsAsync(assignmentId, withAnswers: true);
            if (qs.Count == 0) throw new McqException("This test has no questions.");

            var given = new Dictionary<int, int?>();
            foreach (var a in answers ?? new())
            {
                var q = qs.FirstOrDefault(x => x.Id == a.QuestionId) ?? throw new McqException("An answer does not belong to this test.");
                if (a.OptionId.HasValue && !q.Options.Any(o => o.Id == a.OptionId)) throw new McqException("An answer does not belong to this test.");
                given[a.QuestionId] = a.OptionId;
            }

            int score = 0, total = 0, correct = 0;
            var rows = new List<(int Qid, int? Opt, bool Ok, int Marks)>();
            foreach (var q in qs)
            {
                total += q.Marks;
                given.TryGetValue(q.Id, out int? opt);
                bool ok = opt.HasValue && q.Options.Any(o => o.Id == opt && o.IsCorrect);
                if (ok) { score += q.Marks; correct++; }
                rows.Add((q.Id, opt, ok, ok ? q.Marks : 0));
            }

            var now = NowIst();
            DateTime? started = startedAt.HasValue && startedAt < now && startedAt > now.AddDays(-2) ? startedAt : null;

            await using var db = Open();
            await db.OpenAsync();
            await using var tx = await db.BeginTransactionAsync();
            int? attemptId = await db.ExecuteScalarAsync<int?>(@"
                INSERT INTO hf_tmcq_attempt (assignment_id, student_id, score, total_marks, correct_count, question_count, started_date, submitted_date)
                VALUES (@assignmentId, @studentId, @score, @total, @correct, @count, @started, @now)
                ON CONFLICT (assignment_id, student_id) DO NOTHING RETURNING id",
                new { assignmentId, studentId, score, total, correct, count = qs.Count, started, now }, tx);
            if (attemptId == null) throw new McqException("You have already submitted this test.");
            foreach (var r in rows)
                await db.ExecuteAsync(@"INSERT INTO hf_tmcq_answer (attempt_id, question_id, selected_option_id, is_correct, marks_awarded)
                                        VALUES (@attemptId, @Qid, @Opt, @Ok, @Marks)", new { attemptId, r.Qid, r.Opt, r.Ok, r.Marks }, tx);
            await tx.CommitAsync();
            return (score, total, correct, qs.Count);
        }

        /// <summary>Can this student see this test? (same rule as the list)</summary>
        public async Task<bool> IsForStudentAsync(StudentInfo s, int assignmentId)
            => (await StudentAssignmentsAsync(s)).Any(a => a.Id == assignmentId);
    }
}
