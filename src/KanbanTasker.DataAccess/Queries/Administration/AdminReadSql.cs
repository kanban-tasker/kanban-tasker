using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Runtime.CompilerServices;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

// Identifiers come exclusively from repository constants. All caller values are parameters.
internal sealed class AdminReadSql(KanbanDbContext db, string table, string timeColumn, bool offsetTime = true)
{
    private readonly List<object> parameters = [];
    private readonly List<string> conditions = [];

    public string Parameter(object value)
    {
        parameters.Add(value);
        return "{" + (parameters.Count - 1).ToString(CultureInfo.InvariantCulture) + "}";
    }

    public void Where(string condition) => conditions.Add(condition);

    public void Equal(string column, object? value)
    {
        if (value is not null)
            Where($"\"{column}\" = {Parameter(value)}");
    }

    public string Time(string column, bool offset = true) => db.Database.IsSqlite()
        ? SqliteTime($"\"{column}\"", offset)
        : $"\"{column}\"";

    public string DateParameter(DateTimeOffset value, bool offset = true) => Parameter(
        db.Database.IsSqlite() ? value.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture)
            : offset ? (object)value.ToUniversalTime() : value.UtcDateTime);

    public void Dates(AdminReadFilter filter)
    {
        if (filter.From is { } from)
            Where($"{Time(timeColumn, offsetTime)} >= {DateParameter(from, offsetTime)}");
        if (filter.To is { } to)
            Where($"{Time(timeColumn, offsetTime)} <= {DateParameter(to, offsetTime)}");
    }

    public IQueryable<T> Entities<T>() where T : class
    {
        var sql = $"SELECT * FROM \"{table}\"{Predicate()}";
        return db.Set<T>().FromSql(FormattableStringFactory.Create(sql, parameters.ToArray())).AsNoTracking();
    }

    public Task<int> CountAsync(CancellationToken ct)
    {
        var sql = $"SELECT COUNT(*) AS \"Value\" FROM \"{table}\"{Predicate()}";
        return db.Database.SqlQuery<int>(FormattableStringFactory.Create(sql, parameters.ToArray())).SingleAsync(ct);
    }

    // Projection expressions come exclusively from fixed repository code.
    public Task<T> AggregateAsync<T>(string projection, CancellationToken ct) where T : class
    {
        var sql = $"SELECT {projection} FROM \"{table}\"{Predicate()}";
        return db.Database.SqlQuery<T>(FormattableStringFactory.Create(sql, parameters.ToArray())).SingleAsync(ct);
    }

    // Grouping columns and projections are fixed by the repository, never the request.
    public Task<List<T>> AggregateByAsync<T>(string columns, string projection, CancellationToken ct) where T : class
    {
        var sql = $"SELECT {columns}, {projection} FROM \"{table}\"{Predicate()} GROUP BY {columns}";
        return db.Database.SqlQuery<T>(FormattableStringFactory.Create(sql, parameters.ToArray())).ToListAsync(ct);
    }

    public Task<List<AdminStatusCount>> CountByStatusAsync(CancellationToken ct) =>
        AggregateByAsync<AdminStatusCount>("\"Status\"", "COUNT(*) AS \"Count\"", ct);

    public async Task<List<T>> PageAsync<T>(AdminReadFilter filter, string scope, bool guidId, CancellationToken ct) where T : class
    {
        var sql = PageSql(filter, scope, guidId, "*");
        return await db.Set<T>().FromSql(FormattableStringFactory.Create(sql, parameters.ToArray()))
            .AsNoTracking().ToListAsync(ct);
    }

    // Projection text is supplied only by fixed repository code, never request input.
    public Task<List<T>> ProjectPageAsync<T>(AdminReadFilter filter, string scope, string projection, CancellationToken ct, bool guidId = false)
    {
        var sql = PageSql(filter, scope, guidId, projection);
        return db.Database.SqlQuery<T>(FormattableStringFactory.Create(sql, parameters.ToArray())).ToListAsync(ct);
    }

    private string PageSql(AdminReadFilter filter, string scope, bool guidId, string projection)
    {
        if (filter.Cursor is not null)
        {
            var cursor = ReadCursor(filter.Cursor, scope, guidId);
            var date = DateParameter(cursor.Time, offsetTime);
            var id = Parameter(guidId ? Guid.Parse(cursor.Id) : long.Parse(cursor.Id, CultureInfo.InvariantCulture));
            var time = Time(timeColumn, offsetTime);
            Where($"({time} < {date} OR ({time} = {date} AND \"Id\" < {id}))");
        }

        var limit = filter.PageSize + 1;
        var paging = db.Database.IsSqlServer() ? $" OFFSET 0 ROWS FETCH NEXT {limit} ROWS ONLY" : $" LIMIT {limit}";
        return $"SELECT {projection} FROM \"{table}\"{Predicate()} ORDER BY {Time(timeColumn, offsetTime)} DESC, \"Id\" DESC{paging}";
    }

    public static string Cursor(string scope, DateTimeOffset time, string id) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Position(scope, time, id))));

    public static void ValidateCursor(string? value, string scope, bool guidId)
    {
        if (value is not null)
            ReadCursor(value, scope, guidId);
    }

    private static Position ReadCursor(string value, string scope, bool guidId)
    {
        try
        {
            if (value.Length > 512)
                throw new FormatException();
            var cursor = JsonSerializer.Deserialize<Position>(Convert.FromBase64String(value));
            if (cursor is null || cursor.Scope != scope || cursor.Time == default ||
                (guidId ? !Guid.TryParse(cursor.Id, out _) : !long.TryParse(cursor.Id, out var id) || id <= 0))
                throw new FormatException();
            return cursor;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            throw new ArgumentException("Invalid cursor.");
        }
    }

    private string Predicate() => conditions.Count == 0 ? "" : " WHERE " + string.Join(" AND ", conditions.Select(x => "(" + x + ")"));

    // Preserve seven fractional digits; julianday alone rounds sub-millisecond boundaries.
    internal static string SqliteTime(string column, bool offset = true)
    {
        var suffix = offset ? $" || substr({column}, -6)" : "";
        var length = offset ? $"length({column}) - 26" : $"length({column}) - 20";
        return $"(strftime('%Y-%m-%d %H:%M:%S', substr({column}, 1, 19){suffix}) || '.' || substr((CASE WHEN substr({column}, 20, 1) = '.' THEN substr({column}, 21, {length}) ELSE '' END) || '0000000', 1, 7))";
    }

    private sealed record Position(string Scope, DateTimeOffset Time, string Id);
}

internal sealed class AdminStatusCount
{
    public string Status { get; set; } = string.Empty;
    public int Count { get; set; }
}
