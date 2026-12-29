using System.Data.Common;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfScheduleProjectionRepository
{
    public async Task<ScheduleDaysSummaryDto> ReadDaysAsync(int accountId, Guid projectionId, IReadOnlyList<ScheduleDayWindow> days,
        CancellationToken cancellationToken)
    {
        if (days.Count is < 1 or > 366) throw Error("paging_request_invalid", "The calendar day window is invalid.");
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var projection = await RequireDaysProjectionAsync(db, accountId, projectionId, days, cancellationToken);
        await db.Database.OpenConnectionAsync(cancellationToken);
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandTimeout = db.Database.GetCommandTimeout() ?? 30;
        command.CommandText = DayCountSql(db, days.Count);
        AddDayParameter(command, "@projection", projectionId);
        for (var index = 0; index < days.Count; index++)
        {
            AddDayParameter(command, $"@day{index}", index);
            AddDayParameter(command, $"@from{index}", days[index].FromUtcTicks);
            AddDayParameter(command, $"@to{index}", days[index].ToUtcTicks);
        }
        var counts = new List<CalendarDayCountDto>(days.Count);
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var index = reader.GetInt32(0);
                counts.Add(new(days[index].Date, reader.GetInt64(1)));
            }
        }
        if (counts.Count != days.Count) throw Error("paging_projection_failed", "The calendar summary is incomplete.");
        await RequireVersionAsync(db, projection, cancellationToken);
        if (projection.ExpiresAt <= await DatabaseClock.GetUtcNowAsync(db, cancellationToken))
            throw Error("paging_collection_changed", "Calendar results expired. Refresh this view.");
        return new(projection.Id, counts, projection.SourceVersion);
    }

    private static async Task<Entities.ScheduleProjectionEntity> RequireDaysProjectionAsync(KanbanDbContext db, int accountId,
        Guid projectionId, IReadOnlyList<ScheduleDayWindow> days, CancellationToken cancellationToken)
    {
        var projection = await db.ScheduleProjections.AsNoTracking().SingleOrDefaultAsync(row => row.Id == projectionId && row.UserProfileId == accountId,
            cancellationToken) ?? throw Error("paging_resource_not_found", "Calendar preparation was not found.");
        if (projection.Status != "ready") throw Error("paging_projection_preparing", "Calendar preparation is not complete.");
        if (projection.WorkflowVersion != CurrentWorkflowVersion || projection.ExpiresAt <= await DatabaseClock.GetUtcNowAsync(db, cancellationToken))
            throw Error("paging_collection_changed", "Calendar results expired or require a compatible refresh.");
        await RequireVersionAsync(db, projection, cancellationToken);
        var query = Query(projection);
        if (query.TimeZoneId is { } zone && days.Any(day => !string.Equals(day.TimeZoneId, zone, StringComparison.Ordinal)))
            throw Error("paging_request_invalid", "The day time zone must match the prepared calendar time zone. Refresh this view.");
        if (query.From?.UtcTicks != days[0].FromUtcTicks || query.To?.UtcTicks != days[^1].ToUtcTicks)
            throw Error("paging_request_invalid", "The day window must match the prepared calendar window.");
        return projection;
    }

    private static string DayCountSql(KanbanDbContext db, int count)
    {
        var values = string.Join(",", Enumerable.Range(0, count).Select(index => $"(@day{index},@from{index},@to{index})"));
        // Only fixed identifiers and bounded, generated parameter names are interpolated.
        // All dates, owner-derived projection identities and tick values are parameters.
        var quote = db.Database.IsSqlServer() ? new[] { "[", "]" } : new[] { "\"", "\"" };
        string Identifier(string value) => quote[0] + value + quote[1];
        var countFunction = db.Database.IsSqlServer() ? "COUNT_BIG" : "COUNT";
        var days = db.Database.IsSqlServer()
            ? $"SELECT * FROM (VALUES {values}) AS rows(day,starts,ends)"
            : $"VALUES {values}";
        return $"WITH days(day,starts,ends) AS ({days}) " +
            $"SELECT days.day, {countFunction}(occ.{Identifier("Ordinal")}) FROM days " +
            $"LEFT JOIN {Identifier("ScheduleProjectionOccurrences")} occ ON occ.{Identifier("ProjectionId")} = @projection " +
            $"AND occ.{Identifier("StartsAtTicks")} < days.ends AND occ.{Identifier("EndsAtTicks")} > days.starts " +
            "AND days.starts < days.ends GROUP BY days.day ORDER BY days.day";
    }

    private static void AddDayParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
