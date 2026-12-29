using System.Net;

namespace KanbanTasker.Api.Billing;

internal enum BillingCacheRejectionReason
{
    AccountMissing,
    AccountGenerationChanged,
    UsageGenerationChanged,
    MutationBarrierChanged,
    RefillOwnershipLost
}

public sealed class BillingGatewayException : Exception, KanbanTasker.Application.Billing.IBillingReservationFailure
{
    public BillingGatewayException(
        HttpStatusCode statusCode,
        string title,
        string detail,
        string? traceId,
        string? rawBody,
        string? code = null,
        TimeSpan? retryAfter = null)
        : base(string.IsNullOrWhiteSpace(detail) ? title : detail)
    {
        StatusCode = statusCode;
        Title = title;
        Detail = detail;
        TraceId = traceId;
        RawBody = rawBody;
        Code = code;
        RetryAfter = retryAfter;
    }

    public HttpStatusCode StatusCode { get; }

    public string Title { get; }

    public string Detail { get; }

    public string? TraceId { get; }

    public string? RawBody { get; }

    public string? Code { get; }

    public TimeSpan? RetryAfter { get; }

    internal BillingCacheRejectionReason? CacheRejectionReason { get; init; }

    internal bool MutationPending { get; init; }

    // Only these pre-acceptance codes prove there is no reservation to recover.
    public bool ReservationDefinitelyRejected => StatusCode == HttpStatusCode.Conflict
        && Code is "usage_account_no_credits" or "usage_credits_insufficient";
}
