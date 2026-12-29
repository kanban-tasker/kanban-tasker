using Azure;
using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Ai.Region;

/// <summary>Replicas fetch a private published database outside HTTP request processing.</summary>
public sealed class CountryDatabaseSyncService(
    IOptions<AiRegionOptions> options,
    TimeProvider clock,
    ILogger<CountryDatabaseSyncService> logger,
    MaxMindCountryDatabase database) : BackgroundService
{
    private ETag? _lastVersion;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.StorageBlobUri))
        {
            return;
        }

        if (!TryGetBlobUri(options.Value.StorageBlobUri, out var uri)
            || string.IsNullOrWhiteSpace(options.Value.DatabasePath))
        {
            logger.LogError("Kora region database synchronization configuration is invalid.");
            return;
        }

        BlobClient blob;
        try
        {
            blob = new BlobClient(uri, new DefaultAzureCredential());
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            // A bad credential configuration must not stop ordinary Kanban hosting.
            logger.LogError("Kora database synchronization could not initialize its credential configuration.");
            return;
        }
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        do
        {
            await SynchronizeAsync(blob, stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal static bool TryGetBlobUri(string value, out Uri? uri)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && uri.IsDefaultPort
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment)
            && string.IsNullOrEmpty(uri.UserInfo)
            && uri.Host.EndsWith(".blob.core.windows.net", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Length >= 2;
    }

    internal async Task SynchronizeAsync(BlobClient blob, CancellationToken stoppingToken)
    {
        string? temporary = null;
        try
        {
            var path = Path.GetFullPath(options.Value.DatabasePath);
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            var response = await blob.DownloadStreamingAsync(new BlobDownloadOptions
            {
                Conditions = new BlobRequestConditions { IfNoneMatch = File.Exists(path) ? _lastVersion : null }
            }, timeout.Token);
            if (!response.HasValue)
            {
                // Conditional downloads can return a bodyless SDK response rather
                // than throw RequestFailedException for HTTP 304.
                using var unchanged = response.GetRawResponse();
                if (unchanged.Status != 304)
                {
                    throw new InvalidDataException("Country database response has no content.");
                }

                ObservePublisherCheck();
                return;
            }

            await using var content = response.Value.Content;
            if (response.Value.Details.ContentLength is <= 0 or > 64 * 1024 * 1024)
            {
                throw new InvalidDataException("Country database exceeds its supported size.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var output = File.Create(temporary))
            {
                await CopyBoundedAsync(content, output, response.Value.Details.ContentLength, timeout.Token);
            }

            ValidateCandidate(temporary);
            ObservePublisherCheck(response.Value.Details.LastModified);

            File.Move(temporary, path, overwrite: true);
            _lastVersion = response.Value.Details.ETag;
            // Publish to the existing in-memory reader now, rather than leaving a
            // fresh replica unavailable until the independent file poll runs.
            database.Reload();
            logger.LogInformation("Kora region database synchronization completed.");
        }
        catch (RequestFailedException exception) when (exception.Status == 304)
        {
            // The authenticated publisher has not changed this blob.
            ObservePublisherCheck();
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is RequestFailedException or IOException or InvalidDataException
            or UnauthorizedAccessException or Azure.Identity.AuthenticationFailedException
            or MaxMind.Db.InvalidDatabaseException or OperationCanceledException or ArgumentException
            or NotSupportedException)
        {
            logger.LogWarning("Kora region database synchronization failed; existing unexpired data remains in use.");
        }
        finally
        {
            DeleteTemporaryFile(temporary);
        }
    }

    internal void ValidateCandidate(string path)
    {
        using var candidate = new MaxMind.GeoIP2.DatabaseReader(path);
        if (candidate.Metadata.DatabaseType is not ("GeoLite2-Country" or "GeoIP2-Country"))
        {
            throw new InvalidDataException("Unsupported database type.");
        }

        var buildTime = new DateTimeOffset(DateTime.SpecifyKind(candidate.Metadata.BuildDate, DateTimeKind.Utc));
        var age = clock.GetUtcNow() - buildTime;
        if (options.Value.MaximumDatabaseAgeDays is <= 0 or > 7
            || age < TimeSpan.Zero || age > TimeSpan.FromDays(options.Value.MaximumDatabaseAgeDays))
        {
            throw new InvalidDataException("Country database freshness validation failed.");
        }
    }

    private DateTimeOffset? _publisherCheck;

    private void ObservePublisherCheck(DateTimeOffset? lastModified = null)
    {
        _publisherCheck = lastModified ?? _publisherCheck;
        if (_publisherCheck is not { } published) return;
        var age = Math.Max(0, (clock.GetUtcNow() - published).TotalSeconds);
        AiRegionMetrics.PublisherCheckAge.Record(age);
        if (age > TimeSpan.FromDays(3).TotalSeconds)
        {
            logger.LogWarning("Kora database publisher has not completed a successful check for three days.");
        }
    }

    internal static async Task CopyBoundedAsync(Stream content, Stream output, long expectedLength, CancellationToken cancellationToken)
    {
        if (expectedLength is <= 0 or > 64 * 1024 * 1024)
        {
            throw new InvalidDataException("Country database exceeds its supported size.");
        }

        var buffer = new byte[81920];
        long copied = 0;
        int count;
        while ((count = await content.ReadAsync(buffer, cancellationToken)) != 0)
        {
            copied += count;
            if (copied > expectedLength)
            {
                throw new InvalidDataException("Country database exceeds its declared size.");
            }

            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
        }

        if (copied != expectedLength)
        {
            throw new InvalidDataException("Country database download is incomplete.");
        }
    }

    private void DeleteTemporaryFile(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Kora region database temporary file cleanup failed.");
        }
    }
}
