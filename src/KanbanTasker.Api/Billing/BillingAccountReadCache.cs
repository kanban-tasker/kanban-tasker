using System.Globalization;
using System.Net;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Api.Billing;

/// <summary>Rechecks durable invalidation on cache hits and before a refill can publish.</summary>
internal sealed class BillingAccountReadCache(
    IBillingReadCache reads,
    IBillingCacheGenerationRepository generations,
    ILogger logger)
{
    public async Task<T> ReadAsync<T>(
        string accountId,
        string key,
        TimeSpan ttl,
        Func<Task<T>> factory,
        CancellationToken cancellationToken,
        bool forceRefresh = false,
        string? refreshInvalidationPrefix = null,
        bool includeUsageGeneration = false,
        Func<Task>? prepareRefill = null,
        bool retryUsageSupersession = false)
    {
        if (!int.TryParse(accountId, NumberStyles.None, CultureInfo.InvariantCulture, out var profileId) || profileId <= 0)
        {
            throw AccessChanged(BillingCacheRejectionReason.AccountMissing);
        }

        var generation = await ReadGenerationAsync(profileId, includeUsageGeneration, cancellationToken);
        try
        {
            return await ReadAtGenerationAsync(profileId, generation, key, ttl, factory, cancellationToken,
                forceRefresh, refreshInvalidationPrefix, includeUsageGeneration, prepareRefill);
        }
        catch (BillingGatewayException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var recoverUsage = CanRecoverUsage(exception, generation, includeUsageGeneration,
                retryUsageSupersession, cancellationToken);
            var recoverRefill = CanRecoverRefill(exception, generation);
            ReportRejection(exception.CacheRejectionReason, recoverUsage);
            if (!recoverUsage && !recoverRefill) throw;

            var current = await ReadGenerationAsync(profileId, includeUsageGeneration, cancellationToken);
            if (!CanReadReplacement(generation, current, recoverUsage))
                throw;

            // Discard the superseded value and join/read the current refill once.
            // Never repeat a forced invalidation or cross an account/mutation fence.
            // A second rejection escapes this catch without another recovery attempt.
            using var retry = new BillingReadTiming(recoverUsage ? BillingReadPhase.UsageRetry : BillingReadPhase.RefillRetry);
            return await ReadAtGenerationAsync(profileId, current, key, ttl, factory, cancellationToken,
                false, null, includeUsageGeneration, prepareRefill);
        }
    }

    private async Task<T> ReadAtGenerationAsync<T>(
        int profileId, BillingCacheStamp generation, string key, TimeSpan ttl, Func<Task<T>> factory,
        CancellationToken cancellationToken, bool forceRefresh, string? refreshInvalidationPrefix,
        bool includeUsageGeneration, Func<Task>? prepareRefill)
    {
        if (generation.BypassCache)
        {
            // An interrupted remote mutation may still finish. Never republish a
            // possibly pre-mutation value; read Billing directly until reconciled.
            var fresh = await factory();
            await RequireCurrentAsync(profileId, generation, includeUsageGeneration, cancellationToken);
            return fresh;
        }
        var versionedKey = $"{key}:account:{profileId}:epoch:{generation.Account:N}:{generation.Usage:N}";
        var value = await reads.ReadAsync(versionedKey, ttl, async () =>
        {
            var loaded = await factory();
            await RequireCurrentAsync(profileId, generation, includeUsageGeneration, CancellationToken.None);
            return loaded;
        }, cancellationToken, forceRefresh,
            refreshInvalidationPrefix is null ? null : () => InvalidateUsageAsync(profileId),
            refreshInvalidationPrefix,
            prepareRefill is null ? null : async () =>
            {
                await prepareRefill();
                await RequireCurrentAsync(profileId, generation, includeUsageGeneration, CancellationToken.None);
            });

        // Covers cached hits as well as an invalidation racing the initial stamp
        // lookup. New generations never read values stored under older keys.
        await RequireCurrentAsync(profileId, generation, includeUsageGeneration, cancellationToken);
        return value;
    }

    private async Task RequireCurrentAsync(
        int profileId, BillingCacheStamp expected, bool includeUsageGeneration, CancellationToken cancellationToken)
    {
        using var timing = new BillingReadTiming(BillingReadPhase.GenerationCheck);
        var current = await ReadGenerationAsync(profileId, includeUsageGeneration, cancellationToken);
        if (current == expected) return;
        var reason = current.Account != expected.Account
            ? BillingCacheRejectionReason.AccountGenerationChanged
            : current.BypassCache != expected.BypassCache
                ? BillingCacheRejectionReason.MutationBarrierChanged
                : BillingCacheRejectionReason.UsageGenerationChanged;
        throw AccessChanged(reason, current.BypassCache);
    }

    private async Task<BillingCacheStamp> ReadGenerationAsync(
        int profileId, bool includeUsageGeneration, CancellationToken cancellationToken)
    {
        BillingCacheStamp? generation;
        try
        {
            generation = await generations.ReadStampAsync(profileId, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Billing cache authority lookup failed. ErrorType={ErrorType}", exception.GetType().Name);
            throw new BillingGatewayException(HttpStatusCode.ServiceUnavailable, "Billing access unavailable",
                "Billing access could not be verified. Please try again later.", null, null,
                "billing_cache_authority_unavailable", TimeSpan.FromSeconds(1));
        }

        if (generation is null) throw AccessChanged(BillingCacheRejectionReason.AccountMissing);
        return includeUsageGeneration ? generation : generation with { Usage = Guid.Empty };
    }

    private async Task InvalidateUsageAsync(int profileId)
    {
        using var timing = new BillingReadTiming(BillingReadPhase.UsageInvalidation);
        try
        {
            await generations.InvalidateUsageAsync(profileId, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning("Billing usage invalidation failed. ErrorType={ErrorType}", exception.GetType().Name);
            throw new BillingGatewayException(HttpStatusCode.ServiceUnavailable, "Billing access unavailable",
                "Billing access could not be verified. Please try again later.", null, null,
                "billing_cache_authority_unavailable", TimeSpan.FromSeconds(1));
        }
    }

    private static bool CanRecoverUsage(BillingGatewayException exception, BillingCacheStamp generation,
        bool includeUsageGeneration, bool retryUsageSupersession, CancellationToken cancellationToken) =>
        retryUsageSupersession && includeUsageGeneration && !generation.BypassCache
        && !cancellationToken.IsCancellationRequested
        && exception.StatusCode == HttpStatusCode.ServiceUnavailable
        && exception.Code == "billing_access_refresh_required"
        && exception.CacheRejectionReason == BillingCacheRejectionReason.UsageGenerationChanged;

    private static bool CanRecoverRefill(BillingGatewayException exception, BillingCacheStamp generation) =>
        !generation.BypassCache
        && exception.StatusCode == HttpStatusCode.ServiceUnavailable
        && exception.Code == "billing_access_refresh_required"
        && exception.CacheRejectionReason == BillingCacheRejectionReason.RefillOwnershipLost;

    private static bool CanReadReplacement(BillingCacheStamp previous, BillingCacheStamp current, bool recoverUsage) =>
        current.Account == previous.Account && !current.BypassCache
        && (recoverUsage ? current.Usage != previous.Usage : current == previous);

    private void ReportRejection(BillingCacheRejectionReason? reason, bool eligible)
    {
        if (reason is null) return;
        try
        {
            logger.LogWarning(new EventId(2112, "BillingCacheReadRejection"),
                "Billing cache read rejected. Reason={Reason}; UsageRecoveryEligible={UsageRecoveryEligible}", reason, eligible);
        }
        catch { /* Failure-only diagnostics must not change the authority decision. */ }
    }

    private static BillingGatewayException AccessChanged(BillingCacheRejectionReason reason, bool mutationPending = false) => new(
        HttpStatusCode.ServiceUnavailable, "Billing access changed",
        "Refresh Billing access before continuing.", null, null,
        "billing_access_refresh_required", TimeSpan.FromSeconds(1))
    {
        CacheRejectionReason = reason,
        MutationPending = mutationPending
    };
}
