using Npgsql;

namespace HemFoundation.Services
{
    /// <summary>
    /// Admin dashboard counts (Performance / Focused rows of get_overall_dashboardupdated_summary()).
    /// That database function is slow, so the last result is kept in memory and given out at once:
    /// - fresh (under <see cref="FreshFor"/>): returned as is;
    /// - older: returned at once and refreshed in the background (one refresh at a time);
    /// - none yet (first call after start-up): waits for the one running query.
    /// The app also warms it shortly after start-up, so the first admin rarely waits.
    /// </summary>
    public class AdminDashboardCounts
    {
        public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(5);

        public record Row(int SchoolCount, int TotalStudents, int ActiveStudents, int TotalTeachers, int ActiveTeachers,
                          int TotalSelProjects, int FamilyProjects, int IndividualProjects, int GroupPbl)
        {
            public static readonly Row Empty = new(0, 0, 0, 0, 0, 0, 0, 0, 0);
        }

        public record Snapshot(Row Performance, Row Focused, DateTime TakenUtc);

        private readonly IConfiguration _config;
        private readonly ILogger<AdminDashboardCounts> _logger;
        private readonly object _lock = new();
        private Snapshot? _last;
        private Task<Snapshot>? _running;

        public AdminDashboardCounts(IConfiguration config, ILogger<AdminDashboardCounts> logger)
        {
            _config = config;
            _logger = logger;
        }

        public async Task<Snapshot> GetAsync(bool forceRefresh = false)
        {
            var last = _last;
            if (last != null && !forceRefresh)
            {
                if (DateTime.UtcNow - last.TakenUtc > FreshFor) _ = RefreshAsync();   // stale: refresh in background
                return last;
            }
            return await RefreshAsync();
        }

        /// <summary>Runs the query, or joins the one already running.</summary>
        public Task<Snapshot> RefreshAsync()
        {
            lock (_lock)
            {
                if (_running != null) return _running;
                _running = Task.Run(LoadAsync);
                _running.ContinueWith(t =>
                {
                    lock (_lock) _running = null;
                    if (t.IsFaulted) _logger.LogError(t.Exception, "Admin dashboard counts failed");
                }, TaskScheduler.Default);
                return _running;
            }
        }

        private async Task<Snapshot> LoadAsync()
        {
            Row perf = Row.Empty, focused = Row.Empty;
            await using var conn = new NpgsqlConnection(_config.GetConnectionString("DefaultConnection"));
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                "SELECT metric_type, schoolcount, totalstudents, activestudents, totalteachers, activeteachers, totalselprojects, familyprojects, individualprojects, grouppbl FROM public.get_overall_dashboardupdated_summary()",
                conn) { CommandTimeout = 300 };
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                int N(int i) => reader.IsDBNull(i) ? 0 : Convert.ToInt32(reader.GetValue(i));
                var row = new Row(N(1), N(2), N(3), N(4), N(5), N(6), N(7), N(8), N(9));
                string type = reader.IsDBNull(0) ? "" : reader.GetString(0);
                if (type == "Performance") perf = row;
                else if (type == "Focused") focused = row;
            }
            var snap = new Snapshot(perf, focused, DateTime.UtcNow);
            _last = snap;
            return snap;
        }
    }

    /// <summary>Fills the dashboard counts once shortly after start-up.</summary>
    public class AdminDashboardWarmup : BackgroundService
    {
        private readonly AdminDashboardCounts _counts;
        private readonly ILogger<AdminDashboardWarmup> _logger;

        public AdminDashboardWarmup(AdminDashboardCounts counts, ILogger<AdminDashboardWarmup> logger)
        {
            _counts = counts;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
                await _counts.RefreshAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _logger.LogWarning("Dashboard warm-up skipped: {Message}", ex.GetBaseException().Message); }
        }
    }
}
