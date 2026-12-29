using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace KanbanTasker.DataAccess.Diagnostics;

public static class PersistenceTelemetry
{
    public const string SourceName = "KanbanTasker.Persistence";
    public static readonly ActivitySource Source = new(SourceName);
}

/// <summary>Measures logical connection acquisition, including bounded pool waiting and new physical connections.</summary>
public sealed class DatabaseConnectionTimingInterceptor : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) =>
        Record(connection, eventData.Duration, "success");

    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        Record(connection, eventData.Duration, "success");
        return Task.CompletedTask;
    }

    public override void ConnectionFailed(DbConnection connection, ConnectionErrorEventData eventData) =>
        Record(connection, eventData.Duration, "failure", eventData.Exception);

    public override Task ConnectionFailedAsync(DbConnection connection, ConnectionErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        Record(connection, eventData.Duration, "failure", eventData.Exception);
        return Task.CompletedTask;
    }

    private static void Record(DbConnection connection, TimeSpan duration, string outcome, Exception? exception = null)
    {
        if (Activity.Current is not { } parent || !PersistenceTelemetry.Source.HasListeners())
            return;

        var end = DateTimeOffset.UtcNow;
        using var activity = PersistenceTelemetry.Source.StartActivity("db.connection.acquire", ActivityKind.Internal,
            parent.Context, startTime: end - duration);
        activity?.SetTag("kanban.db.pool", connection is Npgsql.NpgsqlConnection ? "product-postgres" : "product-other");
        activity?.SetTag("kanban.db.outcome", outcome);

        if (exception is not null && activity is not null)
        {
            var failure = DatabaseConnectionFailureDiagnostic.From(exception);
            activity.SetTag("kanban.db.error_family", failure.Family);
            activity.SetTag("kanban.db.sql_state", failure.SqlState);
            activity.SetStatus(ActivityStatusCode.Error);
        }

        activity?.SetEndTime(end.UtcDateTime);
    }
}
