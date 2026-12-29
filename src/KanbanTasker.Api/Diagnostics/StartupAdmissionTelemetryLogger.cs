using KanbanTasker.Api.Hosting;
using KanbanTasker.DataAccess.Repositories.Ef;

namespace KanbanTasker.Api.Diagnostics;

/// <summary>Projects only the two typed startup failure events into the existing safe telemetry boundary.</summary>
internal sealed class StartupAdmissionTelemetryLogger<T>(ILoggerFactory factory) : ILogger<T>
{
    private readonly ILogger original = factory.CreateLogger<T>();
    private readonly ILogger telemetry = factory.CreateLogger(SafeTelemetry.LogCategory);
    private static readonly HashSet<string> StartupFields =
        ["TotalMilliseconds", "DeadlineCancelled", "CallerCancelled", "ErrorType"];
    private static readonly HashSet<string> LockFields =
        ["Phase", "ElapsedMilliseconds", "TransactionBeginMilliseconds", "AnchorUpdateMilliseconds", "ErrorType"];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => original.BeginScope(state);

    public bool IsEnabled(LogLevel logLevel) => original.IsEnabled(logLevel)
        || logLevel == LogLevel.Error && telemetry.IsEnabled(logLevel);

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (eventId.Id is 2120 or 2121)
        {
            if (logLevel != LogLevel.Error || exception is not null) return;
            if (IsStartupSource(eventId)) ProjectStartup(state);
            else if (IsLockSource(eventId)) ProjectLock(state);
            return;
        }
        original.Log(logLevel, eventId, state, exception, formatter);
    }

    private static bool IsStartupSource(EventId eventId) => typeof(T) == typeof(RuntimeAdmissionService)
        && eventId.Id == 2120 && eventId.Name == "RuntimeAdmissionStartupFailure";

    private static bool IsLockSource(EventId eventId) => typeof(T) == typeof(EfRuntimeAdmissionRepository)
        && eventId.Id == 2121 && eventId.Name == "RuntimeAdmissionStartupLockFailure";

    private void ProjectStartup<TState>(TState state)
    {
        var fields = ReadFields(state, StartupFields);
        if (fields is null || !TryDuration(fields, "TotalMilliseconds", out var total)
            || fields["DeadlineCancelled"] is not bool deadline || fields["CallerCancelled"] is not bool caller
            || fields["ErrorType"] is not string errorType) return;
        telemetry.LogError(new EventId(2120, "RuntimeAdmissionStartupFailure"),
            "Runtime admission startup failed. TotalMilliseconds={TotalMilliseconds} " +
            "DeadlineCancelled={DeadlineCancelled} CallerCancelled={CallerCancelled} ErrorType={ErrorType}",
            total, deadline, caller, NormalizeErrorType(errorType));
    }

    private void ProjectLock<TState>(TState state)
    {
        var fields = ReadFields(state, LockFields);
        if (fields is null || fields["Phase"] is not string phase || phase is not ("transaction-begin" or "anchor-update")
            || !TryDuration(fields, "ElapsedMilliseconds", out var elapsed)
            || !TryDuration(fields, "TransactionBeginMilliseconds", out var transaction)
            || !TryAnchorDuration(fields["AnchorUpdateMilliseconds"], phase, out var anchor)
            || fields["ErrorType"] is not string errorType) return;
        telemetry.LogError(new EventId(2121, "RuntimeAdmissionStartupLockFailure"),
            "Runtime admission startup lock failed. Phase={Phase} ElapsedMilliseconds={ElapsedMilliseconds} " +
            "TransactionBeginMilliseconds={TransactionBeginMilliseconds} AnchorUpdateMilliseconds={AnchorUpdateMilliseconds} ErrorType={ErrorType}",
            phase, elapsed, transaction, anchor, NormalizeErrorType(errorType));
    }

    private static Dictionary<string, object?>? ReadFields<TState>(TState state, HashSet<string> allowed)
    {
        if (state is not IEnumerable<KeyValuePair<string, object?>> values) return null;
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        var count = 0;
        foreach (var value in values)
        {
            if (++count > allowed.Count + 1) return null;
            if (value.Key == "{OriginalFormat}") continue;
            if (!allowed.Contains(value.Key) || !result.TryAdd(value.Key, value.Value)) return null;
        }
        return result.Count == allowed.Count ? result : null;
    }

    private static bool TryDuration(Dictionary<string, object?> fields, string name, out double result)
    {
        result = 0;
        if (fields[name] is not double value || !ValidDuration(value)) return false;
        result = value;
        return true;
    }

    private static bool TryAnchorDuration(object? value, string phase, out double? result)
    {
        result = null;
        if (phase == "transaction-begin") return value is null;
        if (value is not double duration || !ValidDuration(duration)) return false;
        result = duration;
        return true;
    }

    private static bool ValidDuration(double value) => double.IsFinite(value) && value >= 0 && value <= 600_000;

    private static string NormalizeErrorType(string value) => value switch
    {
        "OperationCanceledException" or "TaskCanceledException" or "TimeoutException" or "InvalidOperationException"
            or "NpgsqlException" or "PostgresException" or "IOException" => value,
        _ => "Other"
    };
}

internal static class StartupAdmissionTelemetryRegistration
{
    internal static IServiceCollection AddStartupAdmissionTelemetry(this IServiceCollection services)
    {
        services.AddSingleton<ILogger<RuntimeAdmissionService>, StartupAdmissionTelemetryLogger<RuntimeAdmissionService>>();
        services.AddSingleton<ILogger<EfRuntimeAdmissionRepository>, StartupAdmissionTelemetryLogger<EfRuntimeAdmissionRepository>>();
        return services;
    }
}
