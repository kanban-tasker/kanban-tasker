namespace KanbanTasker.Application.Email;

public static class EmailDeliveryRetryPolicy
{
    public static TimeSpan MaximumAutomaticRetryAge { get; } = TimeSpan.FromDays(7);

    public static bool IsExpired(DateTimeOffset createdAt, DateTimeOffset currentTime) =>
        createdAt <= currentTime - MaximumAutomaticRetryAge;
}
