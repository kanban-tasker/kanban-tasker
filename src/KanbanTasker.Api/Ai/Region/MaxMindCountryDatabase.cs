using System.Net;
using KanbanTasker.Application.Ai.Region;
using MaxMind.GeoIP2;
using MaxMind.Db;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Ai.Region;

/// <summary>All file I/O is off the request path. A reader cannot be disposed during a lookup.</summary>
public sealed class MaxMindCountryDatabase(
    IOptions<AiRegionOptions> options,
    TimeProvider clock,
    ILogger<MaxMindCountryDatabase> logger) : BackgroundService
{
    private readonly ReaderWriterLockSlim _lock = new();
    private readonly object _reloadLock = new();
    private bool _disposed;
    private DatabaseReader? _reader;
    private DateTimeOffset _buildTime;
    private DateTime _loadedWriteTime;

    public AiRegionLocation Lookup(IPAddress address)
    {
        _lock.EnterReadLock();
        try
        {
            if (_reader is null || !IsFresh(_buildTime))
            {
                return new(null, false);
            }

            return new(_reader.TryCountry(address, out var result) ? result.Country.IsoCode : null, true);
        }
        catch (InvalidDatabaseException)
        {
            return new(null, false);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            Reload();
            if (_reader is not null)
            {
                AiRegionMetrics.DatabaseAge.Record(Math.Max(0, (clock.GetUtcNow() - _buildTime).TotalSeconds));
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private bool IsFresh(DateTimeOffset buildTime)
    {
        var age = clock.GetUtcNow() - buildTime;
        return options.Value.MaximumDatabaseAgeDays is > 0 and <= 7
            && age >= TimeSpan.Zero
            && age <= TimeSpan.FromDays(options.Value.MaximumDatabaseAgeDays);
    }

    internal void Reload()
    {
        // The periodic file poll and completed Blob download share one publication
        // lane. Candidate file I/O still happens outside the lookup lock.
        lock (_reloadLock)
        {
            if (!_disposed)
            {
                ReloadCore();
            }
        }
    }

    private void ReloadCore()
    {
        DatabaseReader? candidate = null;
        try
        {
            var file = new FileInfo(options.Value.DatabasePath);
            if (!file.Exists || file.Length is <= 0 or > 64 * 1024 * 1024)
            {
                return;
            }

            if (file.LastWriteTimeUtc == _loadedWriteTime)
            {
                return;
            }

            candidate = new DatabaseReader(file.FullName, FileAccessMode.Memory);
            var buildTime = new DateTimeOffset(DateTime.SpecifyKind(candidate.Metadata.BuildDate, DateTimeKind.Utc));
            if (candidate.Metadata.DatabaseType is not ("GeoLite2-Country" or "GeoIP2-Country") || !IsFresh(buildTime))
            {
                logger.LogWarning("Kora region database rejected: type or freshness validation failed.");
                return;
            }

            _lock.EnterWriteLock();
            try
            {
                var previous = _reader;
                _reader = candidate;
                candidate = null;
                _buildTime = buildTime;
                _loadedWriteTime = file.LastWriteTimeUtc;
                previous?.Dispose();
            }
            finally
            {
                _lock.ExitWriteLock();
            }

            logger.LogInformation("Kora country database loaded with build time {DatabaseBuildUtc}.", buildTime);
            AiRegionMetrics.Updates.Add(1, new KeyValuePair<string, object?>("outcome", "loaded"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidDatabaseException)
        {
            // Do not export file paths or database contents through exception messages.
            logger.LogWarning("Kora region database update failed; retaining only an unexpired validated reader.");
            AiRegionMetrics.Updates.Add(1, new KeyValuePair<string, object?>("outcome", "load_failed"));
        }
        finally
        {
            candidate?.Dispose();
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        lock (_reloadLock)
        {
            _disposed = true;
            _lock.EnterWriteLock();
            try
            {
                _reader?.Dispose();
                _reader = null;
            }
            finally
            {
                _lock.ExitWriteLock();
            }
        }
    }
}
