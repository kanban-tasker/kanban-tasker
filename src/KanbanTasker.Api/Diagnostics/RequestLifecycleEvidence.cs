namespace KanbanTasker.Api.Diagnostics;

/// <summary>Bounded local observations, not proof of exporter or ingestion completeness.</summary>
public sealed class RequestLifecycleEvidenceEmitter(ILoggerFactory factory, TimeProvider clock)
{
    private readonly ILogger logger = factory.CreateLogger(SafeTelemetry.FailureLogCategory);
    private readonly object gate = new();
    private long windowStarted = clock.GetTimestamp();
    private int reserved;
    private int outstanding;
    private long attempted;
    private long emitted;
    private long suppressed;

    public RequestLifecycleEvidenceScope Begin(string? traceId, string operation, CancellationToken aborted) =>
        new(this, clock, NormalizeTrace(traceId), NormalizeOperation(operation), aborted);

    private static string NormalizeOperation(string operation) => operation switch
    {
        "tasks" or "boards" or "billing" or "paging" or "calendar" or "agenda" => operation,
        _ => "unknown"
    };

    private static string? NormalizeTrace(string? trace) =>
        trace is { Length: 32 } && trace.Any(character => character != '0') &&
        trace.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f') ? trace : null;

    internal void Observe(string? trace, string operation, string kind, TimeSpan elapsed, int? status)
    {
        try
        {
            Observation observation;
            lock (gate)
            {
                if (clock.GetElapsedTime(windowStarted) >= TimeSpan.FromMinutes(1))
                {
                    windowStarted = clock.GetTimestamp();
                    reserved = 0;
                    attempted = emitted = suppressed = 0;
                }
                attempted++;
                if (trace is null || reserved >= 16 || outstanding >= 16)
                {
                    Suppress();
                    return;
                }
                // Counts describe local emission attempts, never successful provider delivery.
                observation = new(this, trace, operation, kind,
                    double.IsFinite(elapsed.TotalMilliseconds) ? Math.Clamp(elapsed.TotalMilliseconds, 0, 3600000) : 0,
                    status is >= 100 and <= 599 ? status : null, attempted, emitted + 1, suppressed);
                reserved++;
                outstanding++;
                emitted++;
            }
            // No ExecutionContext (Activity, scopes or request state) may cross this boundary.
            try
            {
                if (ThreadPool.UnsafeQueueUserWorkItem(static item => item.Owner.Publish(item), observation, preferLocal: false))
                    return;
            }
            catch
            {
                // Queue failure is diagnostic loss, never an application failure.
            }
            lock (gate)
            {
                outstanding--;
                Suppress();
            }
        }
        catch
        {
            // Diagnostic clocks and listeners must not affect cancellation or HTTP outcomes.
        }
    }

    private void Publish(Observation observation)
    {
        try
        {
            logger.LogWarning(
                "Request lifecycle observed. Kind={Kind}; TraceId={TraceId}; Operation={Operation}; DurationMs={DurationMs}; StatusKnown={StatusKnown}; StatusCode={StatusCode}; Attempted={Attempted}; Emitted={Emitted}; Suppressed={Suppressed}; LocalEmissionBounded={LocalEmissionBounded}; DownstreamCoverage={DownstreamCoverage}",
                observation.Kind, observation.Trace, observation.Operation, observation.Duration,
                observation.Status.HasValue, observation.Status, observation.Attempted, observation.Emitted, observation.Suppressed, true, "unknown");
        }
        catch
        {
            // A provider failure is not delivery confirmation and cannot escape a worker callback.
        }
        finally
        {
            lock (gate) { outstanding--; }
        }
    }

    private void Suppress()
    {
        suppressed++;
    }

    private sealed record Observation(RequestLifecycleEvidenceEmitter Owner, string? Trace, string Operation,
        string Kind, double Duration, int? Status, long Attempted, long Emitted, long Suppressed);
}

/// <summary>Owns registration disposal separately from the context-free callback state.</summary>
public sealed class RequestLifecycleEvidenceScope : IDisposable
{
    private readonly ObservationState observation;
    private readonly CancellationTokenRegistration registration;

    internal RequestLifecycleEvidenceScope(RequestLifecycleEvidenceEmitter emitter, TimeProvider clock,
        string? trace, string operation, CancellationToken aborted)
    {
        observation = new(emitter, clock, trace, operation);
        registration = aborted.UnsafeRegister(static value => ((ObservationState)value!).Abort(), observation);
    }

    public void Complete(int status)
    {
        try
        {
            observation.Complete(status);
        }
        finally
        {
            registration.Unregister();
        }
    }

    public void Dispose()
    {
        observation.Close();
        registration.Unregister();
    }

    // Only fixed immutable evidence, a monotonic clock and the atomic deduplication word are retained.
    private sealed class ObservationState(RequestLifecycleEvidenceEmitter emitter, TimeProvider clock,
        string? trace, string operation)
    {
        private readonly long started = clock.GetTimestamp();
        private int state; // 0=open, 1=observed, 2=closed without an observation.

        public void Abort()
        {
            if (Interlocked.CompareExchange(ref state, 1, 0) != 0)
                return;
            try { emitter.Observe(trace, operation, "client-abort", clock.GetElapsedTime(started), null); }
            catch { /* Cancellation remains independent of diagnostics. */ }
        }

        public void Complete(int status)
        {
            var elapsed = clock.GetElapsedTime(started);
            // This threshold describes a slow observation; it does not enforce a deadline.
            var slow = elapsed >= TimeSpan.FromSeconds(5) && status is >= 100 and < 500;
            if (Interlocked.CompareExchange(ref state, slow ? 1 : 2, 0) == 0 && slow)
                emitter.Observe(trace, operation, "slow-completion", elapsed, status);
        }

        public void Close() => Interlocked.CompareExchange(ref state, 2, 0);
    }
}
