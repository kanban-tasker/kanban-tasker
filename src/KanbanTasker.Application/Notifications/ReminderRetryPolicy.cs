namespace KanbanTasker.Application.Notifications;

internal static class ReminderRetryPolicy
{
    private static readonly TimeSpan MaximumDelay = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan MaximumJitter = TimeSpan.FromSeconds(30);

    public static DateTime GetNextAttemptAt(
        DateTime now,
        long jobId,
        int attemptCount,
        TimeSpan? providerRetryAfter)
    {
        var exponentialDelay = TimeSpan.FromMinutes(
            Math.Min(MaximumDelay.TotalMinutes, Math.Pow(2, Math.Max(0, attemptCount - 1))));
        var requestedDelay = providerRetryAfter is { } retryAfter && retryAfter > exponentialDelay
            ? retryAfter
            : exponentialDelay;
        // Cap our backoff, never shorten a provider's minimum. The caller expires
        // the job if it cannot retry inside the remaining reminder window.
        if (requestedDelay >= DateTime.MaxValue - now - MaximumJitter) return DateTime.MaxValue;
        var jitterWindow = Math.Min(MaximumJitter.TotalSeconds, requestedDelay.TotalSeconds * 0.2);
        var jitterSlots = Math.Max(1, (int)Math.Floor(jitterWindow) + 1);
        var jitterSeconds = Math.Abs((jobId * 31L + attemptCount * 17L) % jitterSlots);
        return now.Add(requestedDelay).AddSeconds(jitterSeconds);
    }
}
