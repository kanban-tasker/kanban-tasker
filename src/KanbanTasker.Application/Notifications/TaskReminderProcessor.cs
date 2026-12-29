using KanbanTasker.DataAccess;
using KanbanTasker.Application.Workers;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Globalization;
using System.Text.Json;

namespace KanbanTasker.Application.Notifications;

public sealed partial class TaskReminderProcessor(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    ITaskReminderAttemptRepository attempts,
    IEnumerable<IPushDeliveryProvider> providers,
    IOptions<NotificationOptions> options,
    TimeProvider timeProvider,
    ILogger<TaskReminderProcessor> logger,
    IWorkerShutdown? shutdown = null,
    IReminderAttemptObserver? observer = null) : ITaskReminderProcessor
{
    private readonly SemaphoreSlim _processing = new(1, 1);

    public async Task<int> ProcessDueAsync(CancellationToken cancellationToken = default)
    {
        using var claims = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown?.StoppingToken ?? default);
        if (!await _processing.WaitAsync(0, claims.Token)) return 0;
        try
        {
            var now = timeProvider.GetUtcNow().UtcDateTime;
            await ReconcileExpiredJobsAsync(now, claims.Token);
            await ReconcileArchivedWorkspaceJobsAsync(now, claims.Token);
            var worker = options.Value.ReminderWorker;
            var cutoff = now.Subtract(ReminderFreshnessPolicy.GetWindow(worker));
            var candidates = await attempts.FindDueAsync(now, cutoff, Math.Clamp(worker.BatchSize, 1, 250), claims.Token);
            var count = 0;
            foreach (var id in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (claims.IsCancellationRequested) break;
                now = timeProvider.GetUtcNow().UtcDateTime;
                cutoff = now.Subtract(ReminderFreshnessPolicy.GetWindow(worker));
                var leaseSeconds = Math.Clamp(worker.LockSeconds, 15, 600);
                var job = await attempts.TryClaimAsync(id, now, cutoff, leaseSeconds, claims.Token);
                if (job is null) continue;
                ObserveAttempt(job, ReminderAttemptPhase.Claimed);
                count++;
                await ProcessWithOwnershipAsync(job, leaseSeconds, cancellationToken);
            }

            return count;
        }
        finally
        {
            _processing.Release();
        }
    }

    public async Task<DateTime?> GetNextWakeupAsync(CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await ReconcileExpiredJobsAsync(now, cancellationToken);
        await ReconcileArchivedWorkspaceJobsAsync(now, cancellationToken);
        var freshnessCutoff = now.Subtract(ReminderFreshnessPolicy.GetWindow(options.Value.ReminderWorker));
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.TaskReminderJobs.AsNoTracking()
            .Where(job => job.Status == NotificationConstants.ReminderStatusScheduled &&
                          job.NotifyAt > freshnessCutoff &&
                          job.Workspace != null &&
                          job.Workspace.ArchivedAt == null)
            .OrderBy(job => job.NextAttemptAt)
            .Select(job => (DateTime?)job.NextAttemptAt)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task ProcessJobAsync(TaskReminderJobEntity job, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        if (IsExpired(job.NotifyAt))
        {
            await TryFinishAsync(db, job, cancellationToken, expired: true);
            return;
        }

        var task = await db.Tasks.AsNoTracking()
            .Include(item => item.Board)
            .SingleOrDefaultAsync(item => item.Id == job.TaskId, cancellationToken);

        if (task == null || task.Board == null || task.Board.WorkspaceId != job.WorkspaceId ||
            task.Board.ArchivedAt != null || task.IsArchived || task.ArchivedAt != null || task.FinishedAt != null)
        {
            await TryCancelOwnedJobAsync(job, "reminder_ineligible", "The task is no longer eligible for reminders.", cancellationToken);
            return;
        }

        if (!await attempts.CanDeliverAsync(job.Id, job.LockedBy, cancellationToken))
        {
            return;
        }

        var preference = await db.NotificationPreferences.AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserProfileId == job.UserProfileId, cancellationToken);
        if (preference?.DueRemindersPushEnabled == false)
        {
            if (!await RecordSkippedAsync(job, "preferences_disabled", cancellationToken)) return;
            await TryFinishAsync(db, job, cancellationToken);
            return;
        }

        var progress = new DispatchProgress();
        await foreach (var endpointId in ReadEndpointIdsAsync(db, job, cancellationToken))
        {
            if (!await DispatchEndpointAsync(db, job, task, endpointId, progress, cancellationToken)) return;
        }

        if (progress.NextAttemptAt is { } next && job.AttemptCount + 1 < Math.Clamp(options.Value.ReminderWorker.MaxAttempts, 1, 20))
        {
            await attempts.TransitionAsync(job.Id, job.LockedBy,
                new ReminderAttemptTransition(ReminderAttemptDisposition.Retry, job.AttemptCount + 1, next,
                    "transient_delivery_failure", "One or more push endpoints failed transiently."), cancellationToken);
        }
        else
        {
            await TryFinishAsync(db, job, cancellationToken, expired: progress.RetryExpired, noEndpoints: !progress.SawEndpoint);
        }
    }

    private async Task<bool> DispatchEndpointAsync(KanbanDbContext db, TaskReminderJobEntity job, TaskEntity task,
        long endpointId, DispatchProgress progress, CancellationToken cancellationToken)
    {
        NotificationPushEndpointEntity? rejected = null;
        while (true)
        {
            if (!await attempts.CanDeliverAsync(job.Id, job.LockedBy, cancellationToken)) return false;
            // Never send using an address captured before the previous provider request.
            var endpoint = await PendingEndpoints(db, job).SingleOrDefaultAsync(x => x.Id == endpointId, cancellationToken);
            if (endpoint == null || (rejected != null && !IsReplacement(rejected, endpoint))) return true;
            if (IsExpired(job.NotifyAt))
            {
                await TryFinishAsync(db, job, cancellationToken, expired: true);
                return false;
            }

            progress.SawEndpoint = true;
            var provider = providers.FirstOrDefault(item => item.Provider == endpoint.Provider);
            if (provider == null)
                return await RecordAttemptAsync(job, endpoint, ReminderDeliveryOutcome.Skipped,
                    "provider_unavailable", "Push provider is not configured.", cancellationToken);

            var result = await SendToProviderAsync(provider, endpoint, task, job, cancellationToken);
            var outcome = DeliveryOutcome(result);
            DateTime? retryAt = null;
            if (outcome == ReminderDeliveryOutcome.TransientFailure)
            {
                var next = ReminderRetryPolicy.GetNextAttemptAt(timeProvider.GetUtcNow().UtcDateTime,
                    job.Id, job.AttemptCount + 1, result.RetryAfter);
                if (next >= GetExpiresAt(job.NotifyAt))
                {
                    // Only this endpoint ran out of retry time. Other devices can still recover.
                    outcome = ReminderDeliveryOutcome.Expired;
                    progress.RetryExpired = true;
                }
                else
                {
                    retryAt = next;
                    progress.RecordTransient(next);
                }
            }
            if (!await RecordAttemptAsync(job, endpoint, outcome, result.ErrorCode, result.ErrorMessage, cancellationToken, retryAt))
                return false;
            if (result.Disposition == PushDeliveryDisposition.Expired)
            {
                await TryFinishAsync(db, job, cancellationToken, expired: true);
                return false;
            }

            // A permanent error disables the matching registration. Try a rotated one only once,
            // under the same lease, and only if it belongs to this exact device.
            if (outcome == ReminderDeliveryOutcome.PermanentFailure && rejected == null)
            {
                rejected = endpoint;
                continue;
            }
            return true;
        }
    }

    private static bool IsReplacement(NotificationPushEndpointEntity previous, NotificationPushEndpointEntity current) =>
        current.Provider == previous.Provider && current.DeviceId == previous.DeviceId &&
        (current.Address != previous.Address || current.SubscriptionJson != previous.SubscriptionJson ||
         previous.Provider == NotificationConstants.ProviderApns &&
         ApnsEnvironmentMetadata.Read(previous.MetadataJson) != ApnsEnvironmentMetadata.Read(current.MetadataJson));

    private static ReminderDeliveryOutcome DeliveryOutcome(PushDeliveryResult result) => result switch
    {
        { Disposition: PushDeliveryDisposition.Expired } => ReminderDeliveryOutcome.Expired,
        { Succeeded: true } => ReminderDeliveryOutcome.Delivered,
        { Disposition: PushDeliveryDisposition.Rejected } => ReminderDeliveryOutcome.Rejected,
        { PermanentFailure: true } => ReminderDeliveryOutcome.PermanentFailure,
        _ => ReminderDeliveryOutcome.TransientFailure
    };

    private async Task<PushDeliveryResult> SendToProviderAsync(IPushDeliveryProvider provider,
        NotificationPushEndpointEntity endpoint, TaskEntity task, TaskReminderJobEntity job, CancellationToken cancellationToken)
    {
        var message = new PushNotificationMessage(
            "Task reminder",
            BuildReminderBody(task, endpoint),
            job.WorkspaceId,
            job.TaskId,
            $"/boards?workspaceId={job.WorkspaceId}&taskId={job.TaskId}",
            job.Id,
            DateTime.SpecifyKind(job.NotifyAt, DateTimeKind.Utc),
            GetExpiresAt(job.NotifyAt));

        try
        {
            ObserveAttempt(job, ReminderAttemptPhase.DispatchStarted);
            return await provider.SendAsync(
                new PushEndpointDeliveryTarget(
                    endpoint.Id, endpoint.Provider, endpoint.DeviceType, endpoint.DeviceId,
                    endpoint.Address, endpoint.SubscriptionJson, job.UserProfileId,
                    endpoint.Provider == NotificationConstants.ProviderApns
                        ? ApnsEnvironmentMetadata.Read(endpoint.MetadataJson)
                        : null),
                message,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Push delivery failed unexpectedly. EndpointId={EndpointId}; Provider={Provider}; ErrorType={ErrorType}",
                endpoint.Id, endpoint.Provider, ex.GetType().Name);
            return new PushDeliveryResult(false, false, "provider_exception", "Push provider failed.");
        }
        finally
        {
            // This means the call ended, not that the provider accepted delivery.
            ObserveAttempt(job, ReminderAttemptPhase.DispatchReturned);
        }
    }

    private sealed class DispatchProgress
    {
        public bool SawEndpoint { get; set; }
        public bool RetryExpired { get; set; }
        public DateTime? NextAttemptAt { get; private set; }

        public void RecordTransient(DateTime next)
        {
            // Eligible devices share the latest permitted retry time for this job.
            if (NextAttemptAt == null || next > NextAttemptAt) NextAttemptAt = next;
        }
    }

    private static IQueryable<NotificationPushEndpointEntity> PendingEndpoints(KanbanDbContext db, TaskReminderJobEntity job) =>
        db.NotificationPushEndpoints.AsNoTracking()
            .Where(endpoint => endpoint.UserProfileId == job.UserProfileId &&
                endpoint.Status == NotificationConstants.EndpointStatusActive &&
                !db.NotificationDeliveryAttempts.Any(receipt => receipt.TaskReminderJobId == job.Id &&
                    receipt.PushEndpointId == endpoint.Id &&
                    (receipt.Outcome == NotificationConstants.AttemptOutcomeDelivered ||
                     receipt.Outcome == NotificationConstants.AttemptOutcomeRejected ||
                     receipt.Outcome == NotificationConstants.AttemptOutcomeExpired)));

    private static async IAsyncEnumerable<long> ReadEndpointIdsAsync(
        KanbanDbContext db,
        TaskReminderJobEntity job,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var endpoints = PendingEndpoints(db, job);
        var highWatermark = await endpoints.MaxAsync(endpoint => (long?)endpoint.Id, cancellationToken) ?? 0;
        long after = 0;
        while (after < highWatermark)
        {
            var page = await endpoints.Where(endpoint => endpoint.Id > after && endpoint.Id <= highWatermark)
                .OrderBy(endpoint => endpoint.Id).Select(endpoint => endpoint.Id).Take(50).ToListAsync(cancellationToken);
            if (page.Count == 0) yield break;
            foreach (var id in page) yield return id;
            after = page[^1];
        }
    }

    private async Task TryFinishAsync(KanbanDbContext db, TaskReminderJobEntity job, CancellationToken cancellationToken,
        bool expired = false, bool noEndpoints = false)
    {
        var receipt = await ReminderDeliveryHistory.ForJobAsync(db, job.Id, cancellationToken);
        if (noEndpoints && receipt == null)
        {
            if (!await RecordSkippedAsync(job, "no_active_endpoints", cancellationToken)) return;
            receipt = new(job.Id, NotificationConstants.AttemptOutcomeSkipped, "no_active_endpoints", timeProvider.GetUtcNow().UtcDateTime);
        }

        var transition = receipt?.Outcome switch
        {
            NotificationConstants.AttemptOutcomeDelivered => new ReminderAttemptTransition(ReminderAttemptDisposition.Delivered),
            _ when expired || receipt?.Outcome == NotificationConstants.AttemptOutcomeExpired =>
                new ReminderAttemptTransition(ReminderAttemptDisposition.Expired,
                ErrorCode: NotificationConstants.ReminderErrorDeliveryExpired,
                ErrorMessage: "The reminder delivery window expired."),
            NotificationConstants.AttemptOutcomeSkipped => new ReminderAttemptTransition(ReminderAttemptDisposition.Skipped,
                ErrorCode: receipt.ErrorCode, ErrorMessage: "Push delivery was skipped."),
            _ => new ReminderAttemptTransition(ReminderAttemptDisposition.Failed,
                ErrorCode: string.IsNullOrEmpty(receipt?.ErrorCode) ? "delivery_failed" : receipt.ErrorCode,
                ErrorMessage: "No push provider accepted this reminder.")
        };
        await attempts.TransitionAsync(job.Id, job.LockedBy, transition, cancellationToken);
    }

    private Task<bool> TryCancelOwnedJobAsync(TaskReminderJobEntity job, string code, string message, CancellationToken cancellationToken) =>
        attempts.TransitionAsync(job.Id, job.LockedBy,
            new ReminderAttemptTransition(ReminderAttemptDisposition.Canceled, ErrorCode: code, ErrorMessage: message), cancellationToken);

    private Task<bool> RecordSkippedAsync(TaskReminderJobEntity job, string code, CancellationToken cancellationToken) =>
        RecordAttemptAsync(job, null, ReminderDeliveryOutcome.Skipped, code, string.Empty, cancellationToken);

    private Task<bool> RecordAttemptAsync(TaskReminderJobEntity job, NotificationPushEndpointEntity? endpoint,
        ReminderDeliveryOutcome outcome, string code, string message, CancellationToken cancellationToken, DateTime? retryNotBefore = null) =>
        attempts.RecordDeliveryAsync(job.Id, job.LockedBy,
            new ReminderDeliveryReceipt(endpoint?.Id, endpoint?.Provider ?? string.Empty,
                endpoint?.Address ?? string.Empty, endpoint?.SubscriptionJson ?? string.Empty, outcome, code, message,
                endpoint?.DeviceId, endpoint?.Provider == NotificationConstants.ProviderApns ? endpoint.MetadataJson : null,
                retryNotBefore),
            cancellationToken);

    private bool IsExpired(DateTime notifyAt) =>
        ReminderFreshnessPolicy.IsExpired(
            notifyAt,
            timeProvider.GetUtcNow().UtcDateTime,
            options.Value.ReminderWorker);

    private DateTime GetExpiresAt(DateTime notifyAt) =>
        ReminderFreshnessPolicy.GetExpiresAt(notifyAt, options.Value.ReminderWorker);

    private async Task ReconcileArchivedWorkspaceJobsAsync(DateTime now, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await db.TaskReminderJobs
            .Where(job => job.Status == NotificationConstants.ReminderStatusScheduled &&
                          job.Workspace != null &&
                          job.Workspace.ArchivedAt != null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(job => job.Status, NotificationConstants.ReminderStatusSuspendedWorkspace)
                .SetProperty(job => job.CanceledAt, (DateTime?)null)
                .SetProperty(job => job.LockedBy, string.Empty)
                .SetProperty(job => job.LockedUntil, (DateTime?)null)
                .SetProperty(job => job.LastErrorCode, NotificationConstants.ReminderErrorWorkspaceArchived)
                .SetProperty(job => job.LastErrorMessage, "The reminder is suspended while its workspace is archived.")
                .SetProperty(job => job.UpdatedAt, now), cancellationToken);

        await db.TaskReminderJobs
            .Where(job => job.Status == NotificationConstants.ReminderStatusProcessing &&
                          job.Workspace != null &&
                          job.Workspace.ArchivedAt != null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(job => job.Status, NotificationConstants.ReminderStatusCanceled)
                .SetProperty(job => job.CanceledAt, now)
                .SetProperty(job => job.LockedBy, string.Empty)
                .SetProperty(job => job.LockedUntil, (DateTime?)null)
                .SetProperty(job => job.LastErrorCode, NotificationConstants.ReminderErrorWorkspaceArchivedDuringProcessing)
                .SetProperty(job => job.LastErrorMessage, "The workspace was archived while this reminder was being processed.")
                .SetProperty(job => job.UpdatedAt, now), cancellationToken);
    }

    private async Task ReconcileExpiredJobsAsync(DateTime now, CancellationToken cancellationToken)
    {
        var cutoff = now.Subtract(ReminderFreshnessPolicy.GetWindow(options.Value.ReminderWorker));
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var finalizedCount = await db.TaskReminderJobs
            .Where(job => (job.Status == NotificationConstants.ReminderStatusScheduled ||
                           job.Status == NotificationConstants.ReminderStatusSuspendedWorkspace ||
                           (job.Status == NotificationConstants.ReminderStatusProcessing &&
                            (job.LockedUntil == null || job.LockedUntil <= DateTime.UtcNow))) &&
                          job.NotifyAt <= cutoff)
            // A retry or a lost lease can leave a job unfinished after another endpoint accepted it.
            .Select(job => new
            {
                Job = job,
                AcceptedAt = db.NotificationDeliveryAttempts
                    .Where(receipt => receipt.TaskReminderJobId == job.Id && receipt.Outcome == NotificationConstants.AttemptOutcomeDelivered)
                    .Min(receipt => (DateTime?)receipt.CreatedAt)
            })
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Job.Status, x => x.AcceptedAt == null ? NotificationConstants.ReminderStatusExpired : NotificationConstants.ReminderStatusDelivered)
                .SetProperty(x => x.Job.DeliveredAt, x => x.AcceptedAt)
                .SetProperty(x => x.Job.CanceledAt, x => x.AcceptedAt == null ? now : (DateTime?)null)
                .SetProperty(x => x.Job.LockedBy, string.Empty)
                .SetProperty(x => x.Job.LockedUntil, (DateTime?)null)
                .SetProperty(x => x.Job.LastErrorCode, x => x.AcceptedAt == null ? NotificationConstants.ReminderErrorDeliveryExpired : string.Empty)
                .SetProperty(x => x.Job.LastErrorMessage, x => x.AcceptedAt == null ? "The reminder delivery window expired." : string.Empty)
                .SetProperty(x => x.Job.UpdatedAt, now), cancellationToken);

        if (finalizedCount > 0)
        {
            logger.LogInformation("Finalized {Count} stale task reminder jobs.", finalizedCount);
        }
    }

    private static string BuildReminderBody(TaskEntity task, NotificationPushEndpointEntity endpoint)
    {
        var title = string.IsNullOrWhiteSpace(task.Title) ? "Untitled task" : task.Title.Trim();
        if (task.DueAt is not { } dueAt)
        {
            return $"{title} is due soon.";
        }

        var context = ReminderPresentationContext.FromMetadata(endpoint.MetadataJson);
        if (context.TimeZone is null)
        {
            return $"{title} is due now.";
        }

        var localDueAt = TimeZoneInfo.ConvertTime(dueAt, context.TimeZone);
        return $"{title} is due at {localDueAt.ToString("t", context.Culture)}.";
    }

    private static string Truncate(string value, int maxLength) =>
        string.IsNullOrEmpty(value) || value.Length <= maxLength ? value : value[..maxLength];

    private sealed record ReminderPresentationContext(TimeZoneInfo? TimeZone, CultureInfo Culture)
    {
        public static ReminderPresentationContext FromMetadata(string metadataJson)
        {
            var timeZoneIdentifier = string.Empty;
            var localeIdentifier = string.Empty;

            if (!string.IsNullOrWhiteSpace(metadataJson))
            {
                try
                {
                    using var document = JsonDocument.Parse(metadataJson);
                    if (document.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        timeZoneIdentifier = ReadString(document.RootElement, "timeZoneIdentifier");
                        localeIdentifier = ReadString(document.RootElement, "localeIdentifier");
                    }
                }
                catch (JsonException)
                {
                    // Malformed endpoint metadata should not block reminder delivery.
                }
            }

            return new ReminderPresentationContext(
                ResolveTimeZone(timeZoneIdentifier),
                ResolveCulture(localeIdentifier));
        }

        private static string ReadString(JsonElement root, string name) =>
            root.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
                ? property.GetString()?.Trim() ?? string.Empty
                : string.Empty;

        private static TimeZoneInfo? ResolveTimeZone(string identifier)
        {
            if (string.IsNullOrWhiteSpace(identifier))
            {
                return null;
            }

            var normalizedIdentifier = identifier.Trim();
            var timeZone = TryFindTimeZone(normalizedIdentifier);
            if (timeZone is not null)
            {
                return timeZone;
            }

            if (TimeZoneInfo.TryConvertIanaIdToWindowsId(normalizedIdentifier, out var windowsId))
            {
                return TryFindTimeZone(windowsId);
            }

            if (TimeZoneInfo.TryConvertWindowsIdToIanaId(normalizedIdentifier, out var ianaId))
            {
                return TryFindTimeZone(ianaId);
            }

            return null;
        }

        private static TimeZoneInfo? TryFindTimeZone(string identifier)
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(identifier);
            }
            catch (TimeZoneNotFoundException)
            {
                return null;
            }
            catch (InvalidTimeZoneException)
            {
                return null;
            }
        }

        private static CultureInfo ResolveCulture(string identifier)
        {
            if (string.IsNullOrWhiteSpace(identifier))
            {
                return CultureInfo.GetCultureInfo("en-US");
            }

            try
            {
                return CultureInfo.GetCultureInfo(identifier.Trim().Replace('_', '-'));
            }
            catch (CultureNotFoundException)
            {
                return CultureInfo.GetCultureInfo("en-US");
            }
        }
    }
}
