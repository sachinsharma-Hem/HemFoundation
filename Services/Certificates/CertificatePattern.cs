using Dapper;
using Npgsql;

namespace HemFoundation.Services.Certificates
{
    /// <summary>
    /// Which design a value certificate uses:
    ///   "new" – drawn automatically from the common template (value image, school logo, text)
    ///   "old" – the design uploaded on School → Upload Certificate (text written over it)
    /// Saved per course and school in hf_certificate_pattern
    /// (Data/Scripts/RunOnce_CertificatePattern_2026_12_22.sql).
    /// Lookup: this course + this school → this course, all schools → default (course 0) → "new".
    /// Without the table everything stays on "new".
    /// </summary>
    public static class CertificatePattern
    {
        public const string New = "new";
        public const string Old = "old";

        public static string Normalize(string? v) => string.Equals(v?.Trim(), Old, StringComparison.OrdinalIgnoreCase) ? Old : New;

        public static async Task<string> GetAsync(string cs, int courseId, int instituteId)
        {
            try
            {
                await using var c = new NpgsqlConnection(cs);
                var p = await c.ExecuteScalarAsync<string?>(@"
                    SELECT pattern FROM public.hf_certificate_pattern
                    WHERE (course_id = @courseId AND institute_id = @instituteId)
                       OR (course_id = @courseId AND institute_id = 0)
                       OR (course_id = 0 AND institute_id = 0)
                    ORDER BY CASE WHEN course_id = @courseId AND institute_id = @instituteId AND @instituteId <> 0 THEN 0
                                  WHEN course_id = @courseId THEN 1 ELSE 2 END
                    LIMIT 1", new { courseId, instituteId });
                return Normalize(p);
            }
            catch
            {
                return New;   // table not created yet
            }
        }

        public static async Task SaveAsync(string cs, int courseId, int instituteId, string pattern, string? by)
        {
            await using var c = new NpgsqlConnection(cs);
            await c.ExecuteAsync(@"
                INSERT INTO public.hf_certificate_pattern (course_id, institute_id, pattern, updated_at, updated_by)
                VALUES (@courseId, @instituteId, @pattern, now(), @by)
                ON CONFLICT (course_id, institute_id)
                DO UPDATE SET pattern = EXCLUDED.pattern, updated_at = now(), updated_by = EXCLUDED.updated_by",
                new { courseId = Math.Max(0, courseId), instituteId = Math.Max(0, instituteId), pattern = Normalize(pattern), by });
        }

        public record Row(int course_id, int institute_id, string pattern, DateTime updated_at, string? updated_by, string? course_name, string? institute_name);

        public static async Task<List<Row>> ListAsync(string cs)
        {
            try
            {
                await using var c = new NpgsqlConnection(cs);
                return (await c.QueryAsync<Row>(@"
                    SELECT p.course_id, p.institute_id, p.pattern, p.updated_at, p.updated_by,
                           co.coursename AS course_name, COALESCE(to_jsonb(i)->>'name', to_jsonb(i)->>'Name') AS institute_name
                    FROM public.hf_certificate_pattern p
                    LEFT JOIN public.courses co ON co.courseid = p.course_id
                    LEFT JOIN public.wj_institutes i ON i.instituteid = p.institute_id
                    ORDER BY (p.course_id = 0) DESC, co.coursename, 7")).ToList();
            }
            catch { return new(); }
        }
    }
}
