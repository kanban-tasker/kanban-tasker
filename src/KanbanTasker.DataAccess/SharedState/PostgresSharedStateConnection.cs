using Npgsql;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.DataAccess.SharedState;

/// <summary>Independent bounded pool; admission remains owned until the actual database operation ends.</summary>
public sealed class PostgresSharedStateConnection : IDisposable
{
    internal const int AsyncCommandTimeoutSeconds = 3;
    internal static readonly TimeSpan AsyncOperationTimeout = TimeSpan.FromSeconds(4);
    private readonly NpgsqlDataSource source;
    private readonly SemaphoreSlim capacity;
    private readonly int maximumConnections;
    private int leased;
    private int acquiring;

    public PostgresSharedStateConnection(string connectionString, PostgresSharedStateOptions options)
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Pooling = true,
            MinPoolSize = options.MinimumConnections,
            MaxPoolSize = options.MaximumConnections,
            Timeout = 2,
            CommandTimeout = 1,
            CancellationTimeout = 250,
            ApplicationName = "KanbanSharedState"
        };
        // Server rejection must have time to arrive before async driver cancellation.
        // The separate one-second synchronous command allowance remains unchanged.
        const string timeouts = "-c statement_timeout=2000 -c lock_timeout=1000";
        var startupOptions = PostgresStartupOptionsAuthority.ResolveOptions(settings.Options,
            Environment.GetEnvironmentVariable("PGOPTIONS"));
        settings.Options = string.IsNullOrEmpty(startupOptions) ? timeouts : $"{startupOptions} {timeouts}";
        var builder = new NpgsqlDataSourceBuilder(settings.ConnectionString) { Name = "KanbanSharedState" };
        source = builder.Build();
        capacity = new(options.MaximumPendingCommands, options.MaximumPendingCommands);
        maximumConnections = options.MaximumConnections;
    }

    public async Task<T> ExecuteAsync<T>(Func<NpgsqlConnection, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken, bool acceptCompletedResultAfterDeadline = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await capacity.WaitAsync(0, cancellationToken))
        {
            throw new SharedStateCommandRejectedException(SharedStateCommandRejection.Capacity);
        }

        var dispatched = false;
        var completed = false;
        var leaseRegistered = false;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(AsyncOperationTimeout);
            T result;
            {
                await using var connection = await OpenAsync(deadline.Token, cancellationToken);
                Interlocked.Increment(ref leased);
                leaseRegistered = true;

                deadline.Token.ThrowIfCancellationRequested();
                dispatched = true;
                result = await operation(connection, deadline.Token);
                completed = true;
                if (!acceptCompletedResultAfterDeadline) deadline.Token.ThrowIfCancellationRequested();
            }
            // A confirmed rate result may already have charged a permit. Do not replace it
            // with an uncertain timeout; caller cancellation and disposal failures still win.
            if (acceptCompletedResultAfterDeadline) cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new SharedStateCommandRejectedException(SharedStateCommandRejection.LockContention);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !dispatched)
        {
            throw new SharedStateCommandRejectedException(SharedStateCommandRejection.Acquisition);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && dispatched && !completed)
        {
            throw new SharedStateOperationCanceledException(cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The shared-state operation exceeded its bounded deadline.");
        }
        finally
        {
            // The using scope has finished disposal, including bounded cancellation cleanup.
            if (leaseRegistered) Interlocked.Decrement(ref leased);
            capacity.Release();
        }
    }

    internal static NpgsqlCommand CreateAsyncCommand(string text, NpgsqlConnection connection) =>
        new(text, connection) { CommandTimeout = AsyncCommandTimeoutSeconds };

    internal async Task<T> ExecuteRateAdmissionAsync<T>(Func<NpgsqlConnection, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await capacity.WaitAsync(0, cancellationToken))
            throw new SharedStateCommandRejectedException(SharedStateCommandRejection.Capacity);

        var dispatched = false;
        var leaseRegistered = false;
        T result;
        try
        {
            using var deadline = new CancellationTokenSource(AsyncOperationTimeout);
            using var acquisition = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
            await using var connection = await OpenAsync(acquisition.Token, cancellationToken);
            Interlocked.Increment(ref leased);
            leaseRegistered = true;
            acquisition.Token.ThrowIfCancellationRequested();
            dispatched = true;
            // Once admitted, settle the charged permit under the original work budget.
            // Request abort must not interrupt SQL or its cleanup and make the result unknown.
            result = await ExecuteRateAdmissionCommandAsync(operation, connection, deadline.Token);
        }
        catch (SharedStateCommandRejectedException exception) when (
            exception.Reason is SharedStateCommandRejection.StatementCancellation or SharedStateCommandRejection.LockContention)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (OperationCanceledException) when (!dispatched && cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (!dispatched)
        {
            throw new SharedStateCommandRejectedException(SharedStateCommandRejection.Acquisition);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("The shared-state operation exceeded its bounded deadline.");
        }
        finally
        {
            if (leaseRegistered) Interlocked.Decrement(ref leased);
            capacity.Release();
        }
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    private static async Task<T> ExecuteRateAdmissionCommandAsync<T>(
        Func<NpgsqlConnection, CancellationToken, Task<T>> operation, NpgsqlConnection connection,
        CancellationToken deadline)
    {
        try { return await operation(connection, deadline); }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable
            && connection.State == System.Data.ConnectionState.Open)
        {
            throw new SharedStateCommandRejectedException(SharedStateCommandRejection.LockContention);
        }
    }

    public T Execute<T>(Func<NpgsqlConnection, T> operation)
    {
        if (!capacity.Wait(0))
        {
            throw new SharedStateCommandRejectedException(SharedStateCommandRejection.Capacity);
        }

        var leaseRegistered = false;
        try
        {
            // Native Open/Execute APIs use the same bounded pool and server deadlines.
            var openingStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            using var connection = Open();
            Interlocked.Increment(ref leased);
            leaseRegistered = true;

            // Unlike async operations, native synchronous commands cannot share a
            // cancellation deadline. Reserve their unchanged one-second allowance;
            // a late healthy connection returns to the pool without dispatching SQL.
            if (System.Diagnostics.Stopwatch.GetElapsedTime(openingStarted) >= TimeSpan.FromSeconds(1))
                throw new SharedStateCommandRejectedException(SharedStateCommandRejection.Acquisition);

            return operation(connection);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw new SharedStateCommandRejectedException(SharedStateCommandRejection.LockContention);
        }
        finally
        {
            // The using scope has finished disposal, including bounded cancellation cleanup.
            if (leaseRegistered) Interlocked.Decrement(ref leased);
            capacity.Release();
        }
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken deadline, CancellationToken caller)
    {
        using var activity = StartAcquisition();
        Interlocked.Increment(ref acquiring);
        var observation = activity is null ? default : ObserveAcquisition();
        try
        {
            var connection = await source.OpenConnectionAsync(deadline);
            activity?.SetTag("kanban.db.outcome", "success");
            return connection;
        }
        catch (OperationCanceledException) when (caller.IsCancellationRequested)
        {
            activity?.SetTag("kanban.db.outcome", "canceled");
            throw;
        }
        catch (Exception exception)
        {
            RecordAcquisitionFailure(activity, exception, observation);
            throw new SharedStateCommandRejectedException(SharedStateCommandRejection.Acquisition);
        }
        finally
        {
            Interlocked.Decrement(ref acquiring);
        }
    }

    private NpgsqlConnection Open()
    {
        using var activity = StartAcquisition();
        Interlocked.Increment(ref acquiring);
        var observation = activity is null ? default : ObserveAcquisition();
        try
        {
            var connection = source.OpenConnection();
            activity?.SetTag("kanban.db.outcome", "success");
            return connection;
        }
        catch (Exception exception)
        {
            RecordAcquisitionFailure(activity, exception, observation);
            throw new SharedStateCommandRejectedException(SharedStateCommandRejection.Acquisition);
        }
        finally
        {
            Interlocked.Decrement(ref acquiring);
        }
    }

    private void RecordAcquisitionFailure(System.Diagnostics.Activity? activity, Exception exception,
        AcquisitionObservation started)
    {
        if (activity is null)
            return;

        var failure = Diagnostics.DatabaseConnectionFailureDiagnostic.From(exception);
        activity.SetTag("kanban.db.outcome", "failure");
        activity.SetTag("kanban.db.error_family", failure.Family);
        activity.SetTag("kanban.db.sql_state", failure.SqlState);
        activity.SetStatus(System.Diagnostics.ActivityStatusCode.Error);

        var finished = ObserveAcquisition();
        SetBoundedCount(activity, "kanban.db.leased_start", started.Leased, maximumConnections);
        SetBoundedCount(activity, "kanban.db.leased_end", finished.Leased, maximumConnections);
        SetBoundedCount(activity, "kanban.db.acquiring_start", started.Acquiring, 1_024);
        SetBoundedCount(activity, "kanban.db.acquiring_end", finished.Acquiring, 1_024);
        SetBoundedCount(activity, "kanban.db.pool_limit", maximumConnections, 32);
        SetBoundedCount(activity, "kanban.db.thread_pool_threads", ThreadPool.ThreadCount, 32_767);
        SetBoundedCount(activity, "kanban.db.thread_pool_queued", ThreadPool.PendingWorkItemCount, 1_000_000);

        var pause = (finished.GcPause - started.GcPause).TotalMilliseconds;
        activity.SetTag("kanban.db.gc_pause_ms", pause is >= 0 and <= 60_000 ? pause : (double?)null);
    }

    private AcquisitionObservation ObserveAcquisition() =>
        new(Volatile.Read(ref leased), Volatile.Read(ref acquiring), GC.GetTotalPauseDuration());

    private static void SetBoundedCount(System.Diagnostics.Activity activity, string name, long value, long maximum) =>
        activity.SetTag(name, value >= 0 && value <= maximum ? value : (long?)null);

    // Independent snapshots, not an atomic pool inventory or proof of the underlying cause.
    private readonly record struct AcquisitionObservation(int Leased, int Acquiring, TimeSpan GcPause);

    private static System.Diagnostics.Activity? StartAcquisition()
    {
        if (System.Diagnostics.Activity.Current is null)
            return null;

        var activity = Diagnostics.PersistenceTelemetry.Source.StartActivity("db.connection.acquire");
        activity?.SetTag("kanban.db.pool", "shared-state-postgres");
        return activity;
    }

    public void Dispose()
    {
        source.Dispose();
        capacity.Dispose();
    }
}
