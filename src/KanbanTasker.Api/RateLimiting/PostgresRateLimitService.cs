using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json;
using KanbanTasker.DataAccess.SharedState;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Api.RateLimiting;

internal sealed class PostgresRateLimitService(ISharedRateLimitRepository store, RequestRateLimitPolicies policies,
    ILogger<PostgresRateLimitService> logger, ISharedStateSchemaReadiness schema, Mcp.Admission.McpSharedRateBudget? mcpBudget = null)
    : BackgroundService, IRequestRateLimiter, ISharedRateLimitReadiness
{
    private readonly TimeSpan recoveryWindow = RequireRecoveryWindow(policies);
    private readonly SharedRateLimitPolicy[] sharedPolicies = policies.Rules.Select(ToPolicy).ToArray();
    private long recoveryStarted = Stopwatch.GetTimestamp();
    private long preparedAt;
    private int stopped;
    private readonly long diagnosticStarted = Stopwatch.GetTimestamp();
    private string? lastAdmissionReason;

    public bool IsReady => Volatile.Read(ref stopped) == 0
        && Stopwatch.GetElapsedTime(Volatile.Read(ref recoveryStarted)) >= recoveryWindow
        && Volatile.Read(ref preparedAt) is > 0 and var prepared
        && Stopwatch.GetElapsedTime(prepared) < TimeSpan.FromSeconds(30);

    public async ValueTask<RateLimitDecision> AcquireAsync(RateLimitRequest request, CancellationToken cancellationToken)
    {
        Validate(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsReady)
        {
            ReportAdmission();
            return Unavailable();
        }

        var limited = mcpBudget?.Applies == true;
        if (limited && !await mcpBudget!.EnterAsync(cancellationToken)) return RateLimitDecision.Unavailable;

        try
        {
            ReportAdmission("ready");
            var shard = int.Parse(request.CallerDigest.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) % 64;
            var result = await store.AcquireAsync(ToPolicy(request.Rule), shard, request.CallerDigest,
                (long)recoveryWindow.TotalMilliseconds, cancellationToken);
            var valid = result.Outcome is >= 0 and <= 2 && result.RetryMilliseconds is >= 0 and <= 86_400_000;
            if (!valid) Report("acquire", "invalid-result");
            else if (result.Outcome == 2) Report("acquire", "counter-unavailable");

            return valid
                ? new((RateLimitOutcome)result.Outcome, TimeSpan.FromMilliseconds(result.RetryMilliseconds))
                : RateLimitDecision.Unavailable;
        }
        catch (SharedStateCommandRejectedException exception)
        {
            Report("acquire", "failure", exception);
            return RateLimitDecision.Unavailable;
        }
        catch (SharedStateOperationCanceledException exception)
        {
            LoseTransport(exception, "acquire");
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            LoseTransport(exception, "acquire");
            return Unavailable();
        }
        finally
        {
            if (limited) mcpBudget!.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            do
            {
                await PrepareAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            Volatile.Write(ref preparedAt, 0);
        }
    }

    private async Task PrepareAsync(CancellationToken stoppingToken)
    {
        var started = Stopwatch.GetTimestamp();
        var phase = "schema";
        try
        {
            if (!await schema.IsReadyAsync(stoppingToken))
            {
                Volatile.Write(ref preparedAt, 0);
                Report(phase, "schema-unready");
                return;
            }

            phase = "prepare";
            var ready = await store.PrepareAsync(sharedPolicies, (long)recoveryWindow.TotalMilliseconds, stoppingToken);
            Volatile.Write(ref preparedAt, ready ? started : 0);
            if (!ready)
                Report(phase, "prepare-unready");
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (SharedStateCommandRejectedException exception)
        {
            Volatile.Write(ref preparedAt, 0);
            Report(phase, "failure", exception);
            logger.LogWarning("Shared PostgreSQL preparation admission unavailable. Reason={Reason}", exception.Reason);
        }
        catch (Exception exception)
        {
            LoseTransport(exception, phase);
        }
    }

    private void LoseTransport(Exception exception, string phase)
    {
        Volatile.Write(ref preparedAt, 0);
        Volatile.Write(ref recoveryStarted, Stopwatch.GetTimestamp());
        Report(phase, "failure", exception, quarantineReset: true);
        logger.LogWarning("Shared PostgreSQL request protection unavailable. ErrorType={ErrorType}", exception.GetType().Name);
    }

    private void ReportAdmission(string? reason = null)
    {
        reason ??= AdmissionReason();
        // Record this request's current admission state, never a prior request's exception.
        if (reason != "ready")
            CreateDiagnostic("admission", reason).CaptureRequestFailure();
        if (Interlocked.Exchange(ref lastAdmissionReason, reason) != reason)
            Report("admission", reason);
    }

    private string AdmissionReason()
    {
        if (Volatile.Read(ref stopped) != 0) return "stopped";
        if (Stopwatch.GetElapsedTime(Volatile.Read(ref recoveryStarted)) < recoveryWindow) return "quarantine";
        return Volatile.Read(ref preparedAt) == 0 ? "preparation-missing" : "preparation-stale";
    }

    private void Report(string phase, string reason, Exception? exception = null, bool quarantineReset = false)
    {
        var diagnostic = CreateDiagnostic(phase, reason, exception, quarantineReset);
        if (phase == "acquire")
            diagnostic.CaptureRequestFailure();
        logger.LogWarning("{DiagnosticMarker}{Diagnostic}", PostgresRateLimitDiagnostic.Marker,
            JsonSerializer.Serialize(diagnostic));
    }

    private PostgresRateLimitDiagnostic CreateDiagnostic(string phase, string reason,
        Exception? exception = null, bool quarantineReset = false)
    {
        var prepared = Volatile.Read(ref preparedAt);
        return PostgresRateLimitDiagnostic.Create(phase, reason, exception, quarantineReset,
            (long)Stopwatch.GetElapsedTime(diagnosticStarted).TotalMilliseconds,
            prepared > 0 ? (long)Stopwatch.GetElapsedTime(prepared).TotalMilliseconds : 0,
            (long)(recoveryWindow - Stopwatch.GetElapsedTime(Volatile.Read(ref recoveryStarted))).TotalMilliseconds);
    }

    private RateLimitDecision Unavailable() => new(RateLimitOutcome.Unavailable,
        TimeSpan.FromMilliseconds(Math.Max(1, (recoveryWindow - Stopwatch.GetElapsedTime(Volatile.Read(ref recoveryStarted))).TotalMilliseconds)));

    private void Validate(RateLimitRequest request)
    {
        if (!Regex.IsMatch(request.CallerDigest, "^[a-f0-9]{64}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
            || !Regex.IsMatch(request.Rule.Name, "^[a-z0-9_-]{1,64}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
            || request.Rule.PermitLimit < 1 || request.Rule.Window < TimeSpan.FromMilliseconds(1)
            || request.Rule.Window > recoveryWindow || request.Rule.QueueLimit != 0)
            throw new ArgumentException("Shared rate-limit rules and caller digests must be normalized and bounded.");
    }

    private static TimeSpan RequireRecoveryWindow(RequestRateLimitPolicies policies)
    {
        var longestWindow = policies.Rules.Max(rule => rule.Window);
        if (longestWindow > TimeSpan.FromDays(1))
        {
            throw new InvalidOperationException("PostgreSQL shared rate-limit windows must not exceed 86400 seconds (24 hours).");
        }

        return longestWindow;
    }

    private static SharedRateLimitPolicy ToPolicy(RateLimitRule rule) => new(rule.Name, rule.PermitLimit, (long)rule.Window.TotalMilliseconds);

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        Volatile.Write(ref stopped, 1);
        return base.StopAsync(cancellationToken);
    }
}
