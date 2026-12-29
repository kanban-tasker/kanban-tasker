using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;

namespace KanbanTasker.DataAccess.Repositories.Ef;

internal static class AdminUserActivityQuery
{
    public static IQueryable<UserProfileEntity> Users(
        KanbanDbContext db, DateTimeOffset now, int? activeDays, int? joinedDays, int? olderThanDays)
    {
        var sql = new AdminReadSql(db, "UserProfiles", "LastSeenAt");
        if (activeDays is int active)
            sql.Where(Within(sql, "LastSeenAt", now, active));
        if (joinedDays is int joined)
            sql.Where(Within(sql, "CreatedAt", now, joined));
        if (olderThanDays is int age)
            sql.Where(OlderThan(sql, now, age));

        return sql.Entities<UserProfileEntity>();
    }

    public static Task<ActivityCounts> CountAsync(KanbanDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var sql = new AdminReadSql(db, "UserProfiles", "LastSeenAt");
        return sql.AggregateAsync<ActivityCounts>(ActivityProjection(sql, now), ct);
    }

    public static Task<List<PlatformActivityCounts>> CountByPlatformAsync(KanbanDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var sql = new AdminReadSql(db, "UserProfiles", "LastSeenAt");
        return sql.AggregateByAsync<PlatformActivityCounts>("\"SignupPlatform\", \"LastSignInPlatform\", \"LastActivePlatform\"", ActivityProjection(sql, now), ct);
    }

    private static string ActivityProjection(AdminReadSql sql, DateTimeOffset now)
    {
        var weekly = Within(sql, "LastSeenAt", now, 7);
        var monthly = Within(sql, "LastSeenAt", now, 30);
        var olderThanWeek = OlderThan(sql, now, 7);
        var olderThanMonth = OlderThan(sql, now, 30);
        return $"""
            COUNT(*) AS "TotalUsers",
            COUNT(CASE WHEN {weekly} THEN 1 END) AS "Active7Days",
            COUNT(CASE WHEN {monthly} THEN 1 END) AS "Active30Days",
            COUNT(CASE WHEN {weekly} AND {olderThanWeek} THEN 1 END) AS "EstablishedActive7Days",
            COUNT(CASE WHEN {monthly} AND {olderThanMonth} THEN 1 END) AS "EstablishedActive30Days"
            """;
    }

    private static string Within(AdminReadSql sql, string column, DateTimeOffset now, int days) =>
        $"{sql.Time(column)} BETWEEN {sql.DateParameter(now.AddDays(-days))} AND {sql.DateParameter(now)}";

    private static string OlderThan(AdminReadSql sql, DateTimeOffset now, int days) =>
        $"{sql.Time("CreatedAt")} < {sql.DateParameter(now.AddDays(-days))}";

    internal class ActivityCounts
    {
        public int TotalUsers { get; set; }
        public int Active7Days { get; set; }
        public int Active30Days { get; set; }
        public int EstablishedActive7Days { get; set; }
        public int EstablishedActive30Days { get; set; }
    }

    internal sealed class PlatformActivityCounts : ActivityCounts
    {
        public string? SignupPlatform { get; set; }
        public string? LastSignInPlatform { get; set; }
        public string? LastActivePlatform { get; set; }
    }
}
