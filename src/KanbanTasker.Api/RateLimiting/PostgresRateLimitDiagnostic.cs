using KanbanTasker.DataAccess.Repositories.Contracts;
using Npgsql;
using System.Diagnostics;

namespace KanbanTasker.Api.RateLimiting;

/// <summary>Fixed diagnostic fields only; never serialize an exception or caller state.</summary>
internal sealed record PostgresRateLimitDiagnostic(string Phase, string Reason, string ErrorFamily,
    string SqlState, string Rejection, bool QuarantineReset, long ProcessElapsedMilliseconds,
    long PreparationAgeMilliseconds, long RecoveryRemainingMilliseconds)
{
    public const string Marker = "KANBAN_POSTGRES_RATE_DIAGNOSTIC ";
    private const string RequestFailureProperty = "kanban.request.protection.failure";

    internal void CaptureRequestFailure() => Activity.Current?.SetCustomProperty(RequestFailureProperty, this);

    internal static PostgresRateLimitDiagnostic? ReadRequestFailure(Activity? activity)
    {
        if (activity?.GetCustomProperty(RequestFailureProperty) is not PostgresRateLimitDiagnostic diagnostic)
            return null;

        // Custom properties are request-local and not exported as Activity tags.
        // Revalidate this typed projection before attaching it to the bounded failure event.
        return diagnostic with
        {
            Phase = diagnostic.Phase is "acquire" or "admission" ? diagnostic.Phase : "unknown",
            Reason = diagnostic.Reason is "failure" or "quarantine" or "preparation-missing" or
                "preparation-stale" or "stopped" or "counter-unavailable" or "invalid-result"
                ? diagnostic.Reason : "unknown",
            ErrorFamily = diagnostic.ErrorFamily is "none" or "command-rejected" or "dispatched-cancellation" or
                "postgres" or "npgsql-timeout" or "npgsql" or "timeout" or "cancellation" or "other"
                ? diagnostic.ErrorFamily : "unknown",
            SqlState = NormalizeSqlState(diagnostic.SqlState),
            Rejection = diagnostic.Rejection is "none" or "capacity" or "acquisition" or "lock-contention" or
                "statement-cancellation" ? diagnostic.Rejection : "unknown"
        };
    }

    public static PostgresRateLimitDiagnostic Create(string phase, string reason, Exception? exception,
        bool quarantineReset, long elapsed, long preparationAge, long recoveryRemaining) => new(
            phase is "acquire" or "schema" or "prepare" or "admission" ? phase : "unknown",
            reason is "failure" or "schema-unready" or "prepare-unready" or "ready" or "quarantine"
                or "preparation-missing" or "preparation-stale" or "stopped" or "counter-unavailable"
                or "invalid-result" ? reason : "unknown",
            ErrorFamilyOf(exception), SqlStateOf(exception), RejectionOf(exception), quarantineReset,
            Math.Max(0, elapsed), Math.Max(0, preparationAge), Math.Max(0, recoveryRemaining));

    private static string ErrorFamilyOf(Exception? exception) => exception switch
    {
        null => "none",
        SharedStateCommandRejectedException => "command-rejected",
        SharedStateOperationCanceledException => "dispatched-cancellation",
        PostgresException => "postgres",
        NpgsqlException { InnerException: TimeoutException } => "npgsql-timeout",
        NpgsqlException => "npgsql",
        TimeoutException => "timeout",
        OperationCanceledException => "cancellation",
        _ => "other"
    };

    private static string SqlStateOf(Exception? exception)
    {
        if (exception is SharedStateCommandRejectedException { Reason: SharedStateCommandRejection.StatementCancellation })
            return "57014";

        // A bounded chain distinguishes a received server error from an opaque driver timeout.
        for (var depth = 0; exception is not null && depth < 4; depth++, exception = exception.InnerException)
        {
            if (exception is PostgresException server)
                return NormalizeServerSqlState(server.SqlState);
        }

        return "none";
    }

    private static string NormalizeSqlState(string value) => value is "none" or "other"
        ? value : NormalizeServerSqlState(value);

    private static string NormalizeServerSqlState(string value) => value is "57014" or "55P03" or
        "57P01" or "57P02" or "57P03" or "08001" or "08003" or "08006" or "40P01" or "40001" or
        "42501" or "42P01" or "42883" or "23503" or "23514" ? value : "other";

    private static string RejectionOf(Exception? exception) => exception switch
    {
        SharedStateCommandRejectedException { Reason: SharedStateCommandRejection.Capacity } => "capacity",
        SharedStateCommandRejectedException { Reason: SharedStateCommandRejection.Acquisition } => "acquisition",
        SharedStateCommandRejectedException { Reason: SharedStateCommandRejection.LockContention } => "lock-contention",
        SharedStateCommandRejectedException { Reason: SharedStateCommandRejection.StatementCancellation } => "statement-cancellation",
        _ => "none"
    };
}
