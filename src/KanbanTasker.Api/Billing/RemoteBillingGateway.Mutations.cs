using System.Globalization;
using System.Net;
using KanbanTasker.Application.Billing;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Api.Billing;

public sealed partial class RemoteBillingGateway
{
    public async Task<BillingUsageCommitResponse> CommitUsageAsync(string accountId, BillingUsageCommitRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = await SendMutationAsync<BillingUsageCommitResponse>(accountId, BillingCacheMutationKind.Commit,
            HttpMethod.Post, "/internal/usage/commit", request, cancellationToken);
        ClearUsageSummaryCache(accountId);
        return result;
    }

    public async Task ReleaseUsageAsync(string accountId, BillingUsageReleaseRequest request,
        CancellationToken cancellationToken = default)
    {
        await SendVoidMutationAsync(accountId, BillingCacheMutationKind.Release,
            HttpMethod.Post, "/internal/usage/release", request, cancellationToken);
        ClearUsageSummaryCache(accountId);
    }

    private Task<T> SendMutationAsync<T>(string accountId, BillingCacheMutationKind kind,
        HttpMethod method, string path, object payload, CancellationToken cancellationToken) =>
        MutateAsync(accountId, kind, async identity =>
        {
            using var response = await SendTrackedMutationAsync(accountId, kind, identity, method, path, payload, cancellationToken);
            return await ReadAsync<T>(response, cancellationToken);
        }, cancellationToken);

    private Task<bool> SendVoidMutationAsync(string accountId, BillingCacheMutationKind kind,
        HttpMethod method, string path, object payload, CancellationToken cancellationToken) =>
        MutateAsync(accountId, kind, async identity =>
        {
            using var response = await SendTrackedMutationAsync(accountId, kind, identity, method, path, payload, cancellationToken);
            return true;
        }, cancellationToken);

    private Task<HttpResponseMessage> SendTrackedMutationAsync(string accountId, BillingCacheMutationKind kind,
        Guid identity, HttpMethod method, string path, object payload, CancellationToken cancellationToken) =>
        kind == BillingCacheMutationKind.Deletion
            ? SendAsync(method, path, payload, cancellationToken)
            : SendAsync(HttpMethod.Post, $"/internal/accounts/{Uri.EscapeDataString(accountId)}/mutations/{identity:D}/{kind}",
                payload, cancellationToken);

    private async Task<T> MutateAsync<T>(string accountId, BillingCacheMutationKind kind,
        Func<Guid, Task<T>> mutation, CancellationToken cancellationToken)
    {
        if (!int.TryParse(accountId, NumberStyles.None, CultureInfo.InvariantCulture, out var profileId) || profileId <= 0)
            throw CacheAuthorityUnavailable();

        Guid identity;
        try { identity = await cacheGenerations.BeginMutationAsync(profileId, kind, cancellationToken, kind == BillingCacheMutationKind.Deletion ? 0 : 1); }
        catch (AccountDeletionAdmissionException) { throw; }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Billing mutation cache barrier failed. ErrorType={ErrorType}", exception.GetType().Name);
            throw CacheAuthorityUnavailable();
        }

        // An exception or crash deliberately leaves the durable barrier open.
        // Reads bypass all cached values; no uncertain financial call is replayed here.
        T result;
        try { result = await mutation(identity); }
        catch (BillingGatewayException failure) when (kind == BillingCacheMutationKind.GooglePlay
            && failure.StatusCode == HttpStatusCode.ServiceUnavailable
            && failure.Code == "google_play_verification_not_started")
        {
            // Billing persisted a rejection before this attempt could enter fulfillment.
            // An ordinary busy response can follow a write and must keep its barrier.
            await CompleteKnownMutationAsync(profileId, identity);
            throw new BillingGatewayException(failure.StatusCode, failure.Title, failure.Detail,
                failure.TraceId, failure.RawBody, "google_play_operation_busy", failure.RetryAfter);
        }
        catch (Exception exception) when (IsDefinitelyRejected(kind, exception))
        {
            await CompleteKnownMutationAsync(profileId, identity);
            throw;
        }
        await CompleteKnownMutationAsync(profileId, identity);
        return result;
    }

    private static bool IsDefinitelyRejected(BillingCacheMutationKind kind, Exception exception) => kind switch
    {
        BillingCacheMutationKind.Reserve => exception is IBillingReservationFailure { ReservationDefinitelyRejected: true },
        // These exact rejections precede Apple fulfillment. Other 4xx responses
        // can follow a partially completed mutation and must remain unresolved.
        BillingCacheMutationKind.Apple => exception is BillingGatewayException error &&
            (error is { StatusCode: HttpStatusCode.BadRequest, Code: "apple_account_binding_mismatch" or "apple_recovery_invalid_proof" }
                or { StatusCode: HttpStatusCode.ServiceUnavailable, Code: "apple_recovery_preflight_unavailable" }
                or { StatusCode: HttpStatusCode.Conflict, Code: "apple_recovery_unavailable" or "apple_recovery_review_required" }
                or { StatusCode: HttpStatusCode.Forbidden, Code: "test_purchase_not_authorized" }),
        _ => false
    };

    private async Task CompleteKnownMutationAsync(int profileId, Guid identity)
    {
        try { await cacheGenerations.CompleteMutationAsync(profileId, identity, CancellationToken.None); }
        catch (Exception exception)
        {
            // Preserve the confirmed remote result rather than encouraging a second
            // purchase. The durable bypass keeps subsequent reads conservative.
            logger.LogWarning("Billing mutation cache reconciliation pending. MutationId={MutationId}; ErrorType={ErrorType}",
                identity, exception.GetType().Name);
        }

    }

    private static BillingGatewayException CacheAuthorityUnavailable() => new(HttpStatusCode.ServiceUnavailable,
        "Billing access unavailable", "Billing access could not be verified. Please try again later.",
        null, null, "billing_cache_authority_unavailable", TimeSpan.FromSeconds(1));
}
