namespace KanbanTasker.Api.Billing;

/// <summary>Bounded local optimization; SQL ownership and durable generations remain authoritative.</summary>
internal sealed class BillingLocalReadFlights(int maximumReaders, int maximumFlights, ILogger? diagnosticLogger = null)
{
    private readonly SemaphoreSlim readers = new(maximumReaders, maximumReaders);
    private readonly object synchronization = new();
    private readonly Dictionary<ReadIdentity, ReadFlight> flights = [];

    public async Task<T> ReadAsync<T>(string key, bool forceRefresh, Func<Task<T>> factory, CancellationToken cancellationToken)
    {
        if (!await readers.WaitAsync(0, cancellationToken))
        {
            BillingAdmissionDiagnostic.Report(diagnosticLogger, BillingAdmissionPhase.LocalReader,
                maximumReaders - readers.CurrentCount, maximumReaders);
            throw SharedBillingReadCache.Unavailable();
        }

        try
        {
            var flight = GetOrStart(key, forceRefresh, factory);
            return await flight.Pending.Value.WaitAsync(cancellationToken);
        }
        finally
        {
            readers.Release();
        }
    }

    private ReadFlight<T> GetOrStart<T>(string key, bool forceRefresh, Func<Task<T>> factory)
    {
        var identity = new ReadIdentity(typeof(T), key, forceRefresh);
        int observedFlights;
        lock (synchronization)
        {
            // A normal read can join a forced refresh, but a forced read cannot join an ordinary refill.
            if (flights.TryGetValue(identity with { ForceRefresh = true }, out var forced)) return (ReadFlight<T>)forced;
            if (flights.TryGetValue(identity, out var existing)) return (ReadFlight<T>)existing;
            observedFlights = flights.Count;
            if (observedFlights < maximumFlights)
            {
                ReadFlight<T>? created = null;
                created = new(() => StartFlight(identity, created!, factory));
                flights.Add(identity, created);
                return created;
            }
        }
        BillingAdmissionDiagnostic.Report(diagnosticLogger, BillingAdmissionPhase.LocalFlight, observedFlights, maximumFlights);
        throw SharedBillingReadCache.Unavailable();
    }

    private Task<T> StartFlight<T>(ReadIdentity identity, ReadFlight<T> flight, Func<Task<T>> factory)
    {
        var pending = CompleteAsync(identity, flight, factory);
        _ = ObserveAsync(pending);
        return pending;
    }

    private static async Task ObserveAsync(Task pending)
    {
        try
        {
            await pending;
        }
        catch
        {
            // The caller may already have cancelled; observe the independent group's late failure.
        }
    }

    private async Task<T> CompleteAsync<T>(ReadIdentity identity, ReadFlight<T> flight, Func<Task<T>> factory)
    {
        try
        {
            return await factory();
        }
        finally
        {
            lock (synchronization)
            {
                if (flights.TryGetValue(identity, out var current) && ReferenceEquals(current, flight)) flights.Remove(identity);
            }
        }
    }

    private sealed record ReadIdentity(Type ValueType, string Key, bool ForceRefresh);

    private abstract class ReadFlight { }

    private sealed class ReadFlight<T>(Func<Task<T>> factory) : ReadFlight
    {
        public Lazy<Task<T>> Pending { get; } = new(factory, LazyThreadSafetyMode.ExecutionAndPublication);
    }
}
