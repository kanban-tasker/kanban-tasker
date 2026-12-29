using KanbanTasker.Application.Notifications;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Notifications;

public sealed class InMemoryTaskReminderWakeupScheduler(
    IServiceScopeFactory scopeFactory,
    IOptions<NotificationOptions> options,
    TimeProvider timeProvider,
    ILogger<InMemoryTaskReminderWakeupScheduler> logger) : ITaskReminderWakeupScheduler, IDisposable
{
    private readonly object _stateGate = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly LifetimeCancellation _lifetimeCancellation = new();
    private ITimer? _timer;
    private Func<CancellationToken, Task>? _onWakeup;
    private Task _wakeupTask = Task.CompletedTask;
    private bool _wakeupRequested;
    private Task _refreshLoopTask = Task.CompletedTask;
    private int _refreshRequested;
    private int _refreshLoopRunning;
    private bool _stopping;
    private bool _disposed;

    public async Task StartAsync(Func<CancellationToken, Task> onWakeup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onWakeup);
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _stopping = false;
            _onWakeup = onWakeup;
        }

        await RefreshAsync(cancellationToken);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (!IsActive())
        {
            return;
        }

        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetimeCancellation.Token);
        var operationToken = linkedCancellation.Token;
        try
        {
            await _gate.WaitAsync(operationToken);
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return;
        }

        try
        {
            if (!IsActive())
            {
                return;
            }

            await using var scope = scopeFactory.CreateAsyncScope();
            var processor = scope.ServiceProvider.GetRequiredService<ITaskReminderProcessor>();
            var next = await processor.GetNextWakeupAsync(operationToken);
            var dueIn = next is null
                ? Timeout.InfiniteTimeSpan
                : new DateTimeOffset(DateTime.SpecifyKind(next.Value, DateTimeKind.Utc)) - timeProvider.GetUtcNow();
            if (next is not null && dueIn < TimeSpan.Zero)
            {
                dueIn = TimeSpan.Zero;
            }

            lock (_stateGate)
            {
                if (_stopping || _disposed)
                {
                    return;
                }

                _timer ??= timeProvider.CreateTimer(OnTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _timer.Change(dueIn, Timeout.InfiniteTimeSpan);
            }

            logger.LogDebug("Task reminder wakeup scheduled. NextWakeup={NextWakeup}", next);
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // Normal scheduler shutdown. The hosted service waits for this operation to drain.
        }
        finally
        {
            _gate.Release();
        }
    }

    public void RequestRefresh()
    {
        if (!IsActive())
        {
            return;
        }

        Interlocked.Exchange(ref _refreshRequested, 1);
        StartRequestedRefreshLoopIfNeeded();
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task wakeupTask;
        Task refreshLoopTask;
        lock (_stateGate)
        {
            _stopping = true;
            _onWakeup = null;
            _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            wakeupTask = _wakeupTask;
            refreshLoopTask = _refreshLoopTask;
        }

        _lifetimeCancellation.Cancel();

        await _gate.WaitAsync(cancellationToken);
        _gate.Release();
        await Task.WhenAll(wakeupTask, refreshLoopTask).WaitAsync(cancellationToken);
    }

    private void OnTimer(object? state)
    {
        Func<CancellationToken, Task>? onWakeup;
        TaskCompletionSource completion;
        lock (_stateGate)
        {
            if (_stopping || _disposed || _onWakeup == null)
            {
                return;
            }

            if (!_wakeupTask.IsCompleted)
            {
                // A one-shot timer can fire while the prior callback is rearming it.
                // Coalesce that notification instead of losing a due batch until polling.
                _wakeupRequested = true;
                return;
            }

            onWakeup = _onWakeup;
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _wakeupTask = completion.Task;
        }

        _ = CompleteWakeupAsync(completion, onWakeup, _lifetimeCancellation.Token);
    }

    private async Task CompleteWakeupAsync(
        TaskCompletionSource completion,
        Func<CancellationToken, Task> onWakeup,
        CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await RunWakeupAsync(onWakeup, cancellationToken);
                lock (_stateGate)
                {
                    if (_wakeupRequested && !_stopping && !_disposed)
                    {
                        _wakeupRequested = false;
                        continue;
                    }

                    _wakeupRequested = false;
                    completion.TrySetResult();
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }
    }

    private async Task RunWakeupAsync(
        Func<CancellationToken, Task> onWakeup,
        CancellationToken cancellationToken)
    {
        try
        {
            await onWakeup(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal scheduler shutdown.
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Task reminder wakeup processing failed.");
        }
        finally
        {
            if (IsActive())
            {
                try
                {
                    await RefreshAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // Normal scheduler shutdown.
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Task reminder wakeup reschedule failed.");
                }
            }
        }
    }

    private async Task RunRequestedRefreshLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested &&
                   Interlocked.Exchange(ref _refreshRequested, 0) == 1)
            {
                try
                {
                    await RefreshAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Requested task reminder wakeup refresh failed.");
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _refreshLoopRunning, 0);
            if (IsActive() && Volatile.Read(ref _refreshRequested) == 1)
            {
                StartRequestedRefreshLoopIfNeeded();
            }
        }
    }

    private void StartRequestedRefreshLoopIfNeeded()
    {
        if (Interlocked.CompareExchange(ref _refreshLoopRunning, 1, 0) != 0)
        {
            return;
        }

        TaskCompletionSource completion;
        lock (_stateGate)
        {
            if (_stopping || _disposed)
            {
                Interlocked.Exchange(ref _refreshLoopRunning, 0);
                return;
            }

            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _refreshLoopTask = completion.Task;
        }

        _ = CompleteRequestedRefreshLoopAsync(completion, _lifetimeCancellation.Token);
    }

    private async Task CompleteRequestedRefreshLoopAsync(
        TaskCompletionSource completion,
        CancellationToken cancellationToken)
    {
        try
        {
            await RunRequestedRefreshLoopAsync(cancellationToken);
            completion.TrySetResult();
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }
    }

    private bool IsActive()
    {
        lock (_stateGate)
        {
            return options.Value.ReminderWorker.Enabled &&
                   _onWakeup != null &&
                   !_stopping &&
                   !_disposed;
        }
    }

    public void Dispose()
    {
        ITimer? timer;
        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }

            _stopping = true;
            _disposed = true;
            _onWakeup = null;
            timer = _timer;
            _timer = null;
        }

        _lifetimeCancellation.Cancel();
        timer?.Dispose();
        _lifetimeCancellation.Dispose();
    }

    private sealed class LifetimeCancellation : IDisposable
    {
        private readonly object _gate = new();
        private readonly CancellationTokenSource _source = new();
        private bool _disposed;

        public LifetimeCancellation()
        {
            Token = _source.Token;
        }

        public CancellationToken Token { get; }

        public bool IsCancellationRequested => Token.IsCancellationRequested;

        public void Cancel()
        {
            lock (_gate)
            {
                if (!_disposed)
                {
                    _source.Cancel();
                }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _source.Dispose();
                _disposed = true;
            }
        }
    }
}
