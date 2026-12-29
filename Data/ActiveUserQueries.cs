using Microsoft.EntityFrameworkCore;

namespace HemFoundation.Data
{
    public static class ActiveUserQueries
    {
        /// <summary>
        /// userid of every active user (users.isactive). The column is bit(1) on some databases and
        /// boolean on others, so it is compared as text. Use it inside a query, e.g.
        /// <c>.Where(x => db.ActiveUserIds().Contains(x.InstituteID))</c>, to keep inactive
        /// (deactivated) affiliates out of dropdowns; it runs as a sub-query in the same SQL.
        /// </summary>
        public static IQueryable<int> ActiveUserIds(this ApplicationDbContext db) =>
            db.Database.SqlQueryRaw<int>(
                @"SELECT userid AS ""Value"" FROM public.users WHERE isactive::text IN ('1', 'true')");
    }
}
