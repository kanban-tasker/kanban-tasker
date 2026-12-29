namespace KanbanTasker.Application.Notifications;

public static class ReminderFreshnessPolicy
{
    public const int DefaultFreshnessWindowMinutes = 120;
    private const int MaximumFreshnessWindowMinutes = 24 * 60;

    public static TimeSpan GetWindow(ReminderWorkerOptions options) =>
        TimeSpan.FromMinutes(Math.Clamp(
            options.FreshnessWindowMinutes,
            1,
            MaximumFreshnessWindowMinutes));

    public static DateTime GetExpiresAt(DateTime notifyAt, ReminderWorkerOptions options) =>
        EnsureUtc(notifyAt).Add(GetWindow(options));

    public static bool IsExpired(DateTime notifyAt, DateTime now, ReminderWorkerOptions options) =>
        GetExpiresAt(notifyAt, options) <= EnsureUtc(now);

    public static int GetRemainingWholeSeconds(DateTime expiresAt, DateTimeOffset now)
    {
        var remaining = EnsureUtc(expiresAt) - now.UtcDateTime;
        return remaining <= TimeSpan.Zero
            ? 0
            : Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
    }

    private static DateTime EnsureUtc(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
}
