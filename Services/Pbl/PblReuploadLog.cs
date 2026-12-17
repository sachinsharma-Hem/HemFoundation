using Dapper;
using Npgsql;

namespace HemFoundation.Services.Pbl
{
    /// <summary>
    /// Re-uploads of PBL work (Data/Scripts/RunOnce_PblReupload_2026_12_17.sql, table hf_pbl_reupload).
    /// A school (Group PBL) or a student (Individual / Family PBL) can upload again after files were lost;
    /// the record keeps its id, its files are replaced, and one row is written here so
    /// Project Evaluation can highlight it until it is evaluated again.
    /// Project types are the ones Project Evaluation uses: group-pbl, individual-projects, family-projects.
    /// Until the script is run, re-upload still works and nothing is highlighted.
    /// </summary>
    public static class PblReuploadLog
    {
        public const string GroupPbl = "group-pbl";
        public const string Individual = "individual-projects";
        public const string Family = "family-projects";

        public static async Task LogAsync(string connectionString, ILogger? logger, string projectType, int projectId,
            int? instituteId, int? studentId, int? reuploadedBy,
            string? oldFile, string? newFile, string? oldVideo = null, string? newVideo = null)
        {
            try
            {
                await using var conn = new NpgsqlConnection(connectionString);
                await conn.ExecuteAsync(@"
                    INSERT INTO public.hf_pbl_reupload
                        (project_type, project_id, institute_id, student_id, reuploaded_by,
                         old_file, new_file, old_video, new_video, reuploaded_on)
                    VALUES (@projectType, @projectId, @instituteId, @studentId, @reuploadedBy,
                            @oldFile, @newFile, @oldVideo, @newVideo, @now)",
                    // Same clock as ProjectEvaluation.EvaluatedDate (DateTime.Now), so "evaluated after the re-upload" compares right.
                    new { projectType, projectId, instituteId, studentId, reuploadedBy, oldFile, newFile, oldVideo, newVideo, now = DateTime.Now });
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "PBL re-upload of {Type} {Id} is saved but not logged (run RunOnce_PblReupload_2026_12_17.sql)", projectType, projectId);
            }
        }

        /// <summary>Latest re-upload time and count per project id for one project type (empty if the table is missing).</summary>
        public static async Task<Dictionary<int, (DateTime LastOn, int Count)>> LatestAsync(System.Data.Common.DbConnection conn, string projectType)
        {
            try
            {
                var rows = await conn.QueryAsync<(int ProjectId, DateTime LastOn, int Count)>(@"
                    SELECT project_id, max(reuploaded_on), count(*)::int
                    FROM public.hf_pbl_reupload
                    WHERE project_type = @projectType
                    GROUP BY project_id", new { projectType });
                return rows.ToDictionary(r => r.ProjectId, r => (r.LastOn, r.Count));
            }
            catch
            {
                return new();
            }
        }
    }
}
