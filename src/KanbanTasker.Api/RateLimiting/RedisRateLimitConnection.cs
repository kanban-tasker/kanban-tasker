using System.Diagnostics;
using KanbanTasker.Api.SharedState;
using StackExchange.Redis;

namespace KanbanTasker.Api.RateLimiting;

/// <summary>Dedicated, bounded Redis transport. Uncertain increments are never retried by this adapter.</summary>
internal sealed class RedisRateLimitConnection : IAsyncDisposable
{
    private readonly IConnectionMultiplexer _connection;
    private readonly SemaphoreSlim _commands;
    private readonly RedisRateLimitOptions _options;
    private readonly TimeSpan _recoveryWindow;
    private readonly object _stateLock = new();
    private long _generation;
    private long _recoverAfter;
    private bool _disposed;

    internal RedisRateLimitConnection(IConnectionMultiplexer connection, RedisRateLimitOptions options, TimeSpan recoveryWindow)
    {
        _connection = connection;
        _options = options;
        _recoveryWindow = recoveryWindow;
        _commands = new SemaphoreSlim(options.MaximumPendingCommands, options.MaximumPendingCommands);
        _connection.ConnectionFailed += OnConnectionChanged;
        _connection.ConnectionRestored += OnConnectionChanged;
        _connection.ConfigurationChanged += OnConfigurationChanged;
        _connection.ConfigurationChangedBroadcast += OnConfigurationChanged;
        Quarantine();
    }

    public bool IsReady
    {
        get
        {
            lock (_stateLock)
            {
                return !_disposed && _connection.IsConnected && Stopwatch.GetTimestamp() >= _recoverAfter;
            }
        }
    }

    public TimeSpan RecoveryDelay
    {
        get
        {
            lock (_stateLock)
            {
                return TimeSpan.FromSeconds(Math.Max(1,
                    (double)(_recoverAfter - Stopwatch.GetTimestamp()) / Stopwatch.Frequency));
            }
        }
    }

    public static async Task<RedisRateLimitConnection> ConnectAsync(
        RedisRateLimitOptions options, string environment, TimeSpan recoveryWindow, CancellationToken cancellationToken)
    {
        options.Validate(environment);
        if (recoveryWindow <= TimeSpan.Zero || recoveryWindow > TimeSpan.FromDays(1))
        {
            throw new ArgumentOutOfRangeException(nameof(recoveryWindow));
        }

        var connection = await RedisConnectionFactory.ConnectAsync(options, environment, "kanban-security-counters", cancellationToken);
        return new RedisRateLimitConnection(connection, options, recoveryWindow);
    }

    internal static ConfigurationOptions CreateConfiguration(RedisRateLimitOptions options) =>
        RedisConnectionFactory.CreateConfiguration(options, "kanban-security-counters");

    public async Task<RedisResult?> EvaluateAsync(
        string script, RedisKey key, RedisValue[] arguments, bool preparing, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!await _commands.WaitAsync(0, cancellationToken))
        {
            return null;
        }

        try
        {
            long generation;
            lock (_stateLock)
            {
                if (_disposed || !_connection.IsConnected ||
                    (!preparing && Stopwatch.GetTimestamp() < _recoverAfter) ||
                    _connection.GetCounters().TotalOutstanding >= _options.MaximumPendingCommands)
                {
                    return null;
                }

                generation = _generation;
            }

            // Await the transport's own deadline even if the HTTP caller disconnects,
            // so cancellation cannot release admission while commands still pile up.
            var result = await _connection.GetDatabase().ScriptEvaluateAsync(script, [key], arguments, CommandFlags.DemandMaster);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_stateLock)
            {
                return !_disposed && generation == _generation ? result : null;
            }
        }
        catch (RedisTimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        catch (RedisException)
        {
            return null;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
        finally
        {
            _commands.Release();
        }
    }

    private void OnConnectionChanged(object? sender, ConnectionFailedEventArgs args) => Quarantine();

    private void OnConfigurationChanged(object? sender, EndPointEventArgs args) => Quarantine();

    private void Quarantine()
    {
        lock (_stateLock)
        {
            _generation++;
            _recoverAfter = Stopwatch.GetTimestamp() + (long)(_recoveryWindow.TotalSeconds * Stopwatch.Frequency);
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
            _generation++;
        }

        _connection.ConnectionFailed -= OnConnectionChanged;
        _connection.ConnectionRestored -= OnConnectionChanged;
        _connection.ConfigurationChanged -= OnConfigurationChanged;
        _connection.ConfigurationChangedBroadcast -= OnConfigurationChanged;
        await _connection.DisposeAsync();
    }
}
