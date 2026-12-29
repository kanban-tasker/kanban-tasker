namespace KanbanTasker.Api.Billing;

/// <summary>Process-local credentials and the original request budget, never shared cached data.</summary>
internal sealed class BillingReadAuthentication(string token, TimeSpan timeout, TimeProvider clock, long startedAt)
{
    public string Token { get; } = token;

    public TimeSpan RemainingTimeout
    {
        get
        {
            var remaining = timeout - clock.GetElapsedTime(startedAt);
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }
}
