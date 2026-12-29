using KanbanTasker.Application.Notifications;
using Xunit;

namespace KanbanTasker.Application.Tests.Notifications;

public sealed class ReminderFreshnessPolicyTests
{
    private static readonly ReminderWorkerOptions Options = new()
    {
        FreshnessWindowMinutes = 120
    };

    [Fact]
    public void GetExpiresAt_TreatsUnspecifiedDatabaseValuesAsUtc()
    {
        var notifyAt = new DateTime(2026, 7, 21, 14, 0, 0, DateTimeKind.Unspecified);

        var expiresAt = ReminderFreshnessPolicy.GetExpiresAt(notifyAt, Options);

        Assert.Equal(new DateTime(2026, 7, 21, 16, 0, 0, DateTimeKind.Utc), expiresAt);
        Assert.Equal(DateTimeKind.Utc, expiresAt.Kind);
    }

    [Fact]
    public void GetExpiresAt_ConvertsLocalValuesByInstant()
    {
        var notifyAt = new DateTime(2026, 7, 21, 14, 0, 0, DateTimeKind.Local);

        var expiresAt = ReminderFreshnessPolicy.GetExpiresAt(notifyAt, Options);

        Assert.Equal(notifyAt.ToUniversalTime().AddHours(2), expiresAt);
        Assert.Equal(DateTimeKind.Utc, expiresAt.Kind);
    }

    [Fact]
    public void IsExpired_UsesTheExactExpirationBoundary()
    {
        var notifyAt = new DateTime(2026, 7, 21, 14, 0, 0, DateTimeKind.Utc);
        var expiresAt = notifyAt.AddHours(2);

        Assert.False(ReminderFreshnessPolicy.IsExpired(notifyAt, expiresAt.AddTicks(-1), Options));
        Assert.True(ReminderFreshnessPolicy.IsExpired(notifyAt, expiresAt, Options));
    }
}
