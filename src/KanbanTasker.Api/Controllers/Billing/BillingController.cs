using System.Globalization;
using KanbanTasker.Api.Auth;
using KanbanTasker.Api.Billing;
using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Api.RateLimiting;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Email;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Controllers;

public sealed class BillingController(
    IBillingGateway billingGateway,
    IBillingAiCreditSnapshotService billingAiCreditSnapshotService,
    IWorkspaceProvisioningService workspaceProvisioningService,
    KanbanAuthService authService,
    IBillingFeatureGate billingFeatureGate,
    IAttachmentStorageUsageService attachmentStorageUsageService,
    IAiUsageEstimator aiUsageEstimator,
    IApiAbuseEventLogger abuseEventLogger,
    ITransactionalEmailOutbox transactionalEmailOutbox,
    ILogger<BillingController> logger,
    IOptions<BillingUsageOptions> usageOptions,
    IOptions<BillingOptions> options,
    KanbanTasker.Application.Ai.Region.IAiRegionalPolicy regionalPolicy) : ApiControllerBase
{
    [HttpGet("plans")]
    public async Task<ActionResult<IReadOnlyList<BillingPlan>>> GetPlans(CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await billingGateway.GetPlansAsync(cancellationToken));
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
    }

    [HttpGet("status")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingRefresh)]
    public async Task<ActionResult<BillingStatus>> GetStatus(
        [FromQuery] bool refresh,
        CancellationToken cancellationToken)
    {
        try
        {
            abuseEventLogger.Record(HttpContext, "billing_refresh_attempted", refresh ? "forced" : "cached", feature: "status");
            var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
            var status = await billingGateway.GetStatusAsync(
                userProfileId.ToString(),
                refresh,
                cancellationToken);
            return Ok(ManagementState(status));
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
    }

    [HttpGet("entitlements")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingRefresh)]
    public async Task<ActionResult<BillingEntitlements>> GetEntitlements(
        [FromQuery] bool refresh,
        CancellationToken cancellationToken)
    {
        try
        {
            abuseEventLogger.Record(HttpContext, "billing_refresh_attempted", refresh ? "forced" : "cached", feature: "entitlements");
            var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
            return Ok(await billingGateway.GetEntitlementsAsync(
                userProfileId.ToString(),
                refresh,
                cancellationToken));
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
    }

    [HttpGet("usage-summary")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingRefresh)]
    public async Task<ActionResult<BillingUsageSummary>> GetUsageSummary(
        [FromQuery] string? meterCode,
        CancellationToken cancellationToken)
    {
        if (!billingGateway.IsEnabled) return BadRequest("Usage summaries are unavailable on this server.");
        try
        {
            abuseEventLogger.Record(HttpContext, "billing_refresh_attempted", "usage", feature: "usage_summary");
            var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
            return Ok(await billingGateway.GetUsageSummaryAsync(
                userProfileId.ToString(),
                meterCode,
                cancellationToken));
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
    }

    /// <summary>Same workspace gate as discovery. No plan, purchase or credit information.</summary>
    // Startup checks force an entitlement refresh by default. Use refresh=false for a
    // cache-eligible check. Purchases and restores still require the full overview.
    [HttpGet("startup-access")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingRefresh)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<StartupAccessResponse>> GetStartupAccess(CancellationToken cancellationToken,
        [FromQuery] bool refresh = true)
    {
        try
        {
            abuseEventLogger.Record(HttpContext, "billing_refresh_attempted", refresh ? "forced" : "cached", feature: "startup_access");
            var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
            await billingFeatureGate.EnsureWorkspaceAccessAllowedAsync(userProfileId.ToString(), cancellationToken, forceRefresh: refresh);
            return Ok(new StartupAccessResponse(WorkspaceAccess: true, BillingEnabled: billingGateway.IsEnabled));
        }
        catch (BillingFeatureDeniedException exception)
        {
            return PaymentRequired(exception);
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
    }

    public sealed record StartupAccessResponse(bool WorkspaceAccess, bool BillingEnabled);

    [HttpGet("overview")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingRefresh)]
    public async Task<ActionResult<BillingOverviewResponse>> GetOverview(
        [FromQuery] bool refresh,
        CancellationToken cancellationToken)
    {
        try
        {
            abuseEventLogger.Record(HttpContext, "billing_refresh_attempted", refresh ? "forced" : "cached", feature: "overview");
            var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
            var accountId = userProfileId.ToString();
            if (!billingGateway.IsEnabled)
            {
                // The same endpoint conveys operator limits and Kora access. No
                // synthetic usage balance or credit data for an unmetered host.
                var access = await billingGateway.GetEntitlementsAsync(accountId, cancellationToken);
                var openStatus = await billingGateway.GetStatusAsync(accountId, cancellationToken);
                var storage = await attachmentStorageUsageService.GetUsageAsync(userProfileId, accountId, cancellationToken);
                return Ok(new BillingOverviewResponse([], openStatus, access, null, storage, BillingEnabled: false));
            }

            var usageMeterCode = usageOptions.Value.MeterCode;

            var plansTask = billingGateway.GetPlansAsync(cancellationToken);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var forceRefresh = refresh || attempt > 0;
                var statusTask = billingGateway.GetStatusAsync(accountId, forceRefresh, cancellationToken);
                var creditSnapshotTask = billingAiCreditSnapshotService.ReadAsync(
                    accountId, usageMeterCode, forceRefresh, cancellationToken);
                await Task.WhenAll(plansTask, statusTask, creditSnapshotTask);
                cancellationToken.ThrowIfCancellationRequested();

                var status = statusTask.Result;
                var creditSnapshot = creditSnapshotTask.Result;
                // A credit snapshot can refresh its entitlements during a Play renewal
                // after the parallel status read has already returned the old period.
                if (CrossedPlayPeriod(status, creditSnapshot.Entitlements)) continue;

                // The attachment policy also reads entitlements. Wait for the snapshot's
                // forced refill and avoid doing storage work for a discarded attempt.
                var storageUsage = await attachmentStorageUsageService.GetUsageAsync(
                    userProfileId, accountId, cancellationToken);
                return Ok(new BillingOverviewResponse(
                    plansTask.Result,
                    ManagementState(status),
                    creditSnapshot.Entitlements,
                    creditSnapshot.UsageSummary,
                    storageUsage,
                    creditSnapshot.AiCredits, billingGateway.IsEnabled));
            }

            throw new BillingAiCreditSnapshotUnavailableException();
        }
        catch (BillingGatewayException exception)
        {
            return WithOverviewRetryAdvice(BillingProblem(exception), exception);
        }
        catch (BillingFeatureDeniedException exception)
        {
            // The attachment policy wraps gateway failures in a feature denial.
            return WithOverviewRetryAdvice(PaymentRequired(exception), exception.InnerException);
        }
        catch (BillingAiCreditSnapshotUnavailableException)
        {
            return Problem(
                detail: "Billing is synchronizing your latest subscription and credit balance. Try again shortly.",
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Billing is synchronizing",
                extensions: new Dictionary<string, object?>
                {
                    ["billingState"] = "synchronizing",
                    ["code"] = "billing_snapshot_transition"
                });
        }
    }

    private static bool CrossedPlayPeriod(BillingStatus status, BillingEntitlements entitlements)
    {
        if (status.Provider != "google_play") return false;

        // Scheduled cancellation is still active through the paid period.
        return (status.SubscriptionStatus, entitlements.SubscriptionStatus) is
            ("expired" or "canceled", "active" or "trialing") or
            ("active" or "trialing", "expired" or "canceled");
    }

    private ObjectResult WithOverviewRetryAdvice(ObjectResult result, Exception? failure)
    {
        // Verification advances the account generation twice. Give the write time
        // to finish before the client's one fresh, independently authorized GET.
        // Change only this response. The same exception can reach other readers.
        if (result.StatusCode == StatusCodes.Status503ServiceUnavailable && failure is BillingGatewayException
            {
                StatusCode: System.Net.HttpStatusCode.ServiceUnavailable,
                Code: "billing_access_refresh_required",
                CacheRejectionReason: BillingCacheRejectionReason.AccountGenerationChanged,
                MutationPending: true
            })
        {
            Response.Headers.RetryAfter = "3";
        }
        return result;
    }

    [HttpGet("storage-usage")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingRefresh)]
    public async Task<ActionResult<Shared.Dto.AttachmentStorageUsageDto>> GetStorageUsage(CancellationToken cancellationToken)
    {
        try
        {
            abuseEventLogger.Record(HttpContext, "billing_refresh_attempted", "usage", feature: "storage_usage");
            var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
            return Ok(await attachmentStorageUsageService.GetUsageAsync(
                userProfileId,
                userProfileId.ToString(),
                cancellationToken));
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
        catch (BillingFeatureDeniedException exception)
        {
            return PaymentRequired(exception);
        }
    }

    [HttpPost("checkout")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingCheckout)]
    public async Task<ActionResult<BillingCheckoutResponse>> CreateCheckout(
        BillingCheckoutRequest request,
        CancellationToken cancellationToken)
    {
        abuseEventLogger.Record(HttpContext, "checkout_attempted", "attempted", feature: request.PlanCode);
        if (!options.Value.Enabled)
        {
            abuseEventLogger.Record(HttpContext, "checkout_denied", "billing_disabled", feature: request.PlanCode);
            return BadRequest("Billing is disabled.");
        }

        try
        {
            if (!BillingReturnDestinationPolicy.IsApproved(request.SuccessUrl, options.Value.ApprovedReturnDestinations) ||
                !BillingReturnDestinationPolicy.IsApproved(request.CancelUrl, options.Value.ApprovedReturnDestinations))
                return BadRequest(new { code = "billing_return_url_invalid", error = "Return destination is not approved." });
            var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
            var accountId = userProfileId.ToString();
            var status = ManagementState(await billingGateway.GetStatusAsync(accountId, cancellationToken));
            var entitlements = await billingGateway.GetEntitlementsAsync(accountId, cancellationToken);
            var requestedPlan = await FindPlanAsync(request.PlanCode, cancellationToken);
            if (options.Value.Catalog is { } policy && string.Equals(request.PlanCode, policy.PaidPlanCode, StringComparison.OrdinalIgnoreCase) &&
                !KanbanBillingCatalogValidator.IsPersonalPlanComplete(requestedPlan, policy))
            {
                throw new BillingGatewayException(
                    System.Net.HttpStatusCode.ServiceUnavailable,
                    "Billing access is temporarily unavailable",
                    KanbanBillingCatalogValidator.IncompleteMessage,
                    null,
                    null,
                    KanbanBillingCatalogValidator.IncompleteCode);
            }
            var isRecurringCheckout = IsRecurringPlan(requestedPlan);
            var isCreditTopUp = IsCreditTopUpPlan(requestedPlan);
            var hasPaidSubscription = HasActivePaidSubscription(status);
            var hasAiAssistant = entitlements.GetBoolean("ai_assistant");

            if (options.Value.Catalog is null && (requestedPlan?.CheckoutAvailable != true ||
                status.AccountId != accountId || entitlements.AccountId != accountId ||
                string.IsNullOrEmpty(status.ProductCode) || entitlements.ProductCode != status.ProductCode ||
                (isRecurringCheckout && (status.ManagementMode != "checkout" ||
                    !IndependentCheckout.IsFree(status.SubscriptionStatus, status.AccessSource, status.PlanCode, entitlements.PlanCode)))))
            {
                abuseEventLogger.Record(HttpContext, "checkout_denied", "offer_unavailable", feature: request.PlanCode);
                return Conflict(new { code = "billing_offer_unavailable", error = "Refresh the account and check the available plans." });
            }

            if (hasPaidSubscription && isRecurringCheckout)
            {
                abuseEventLogger.Record(HttpContext, "checkout_conflicted", "active_subscription", feature: request.PlanCode);
                return Conflict(new
                {
                    error = status.ManagementMessage ?? "This account already has an active subscription.",
                    code = "billing_already_active",
                    provider = status.Provider,
                    managementMode = status.ManagementMode,
                    billingState = "active"
                });
            }

            if (!hasAiAssistant && isCreditTopUp)
            {
                abuseEventLogger.Record(HttpContext, "checkout_denied", "subscription_required", feature: request.PlanCode);
                return StatusCode(
                    StatusCodes.Status402PaymentRequired,
                    new
                    {
                        error = "Upgrade before buying additional AI credits.",
                        feature = "ai_assistant",
                        billingState = "required",
                        code = "subscription_required_for_credit_topup"
                    });
            }

            if (isCreditTopUp)
            {
                regionalPolicy.EnsureNewWorkAllowed();
            }

            var billingContact = await authService.GetBillingContactAsync(userProfileId, cancellationToken);
            var checkout = await billingGateway.CreateCheckoutSessionAsync(
                accountId,
                billingContact.Email,
                billingContact.DisplayName,
                request,
                cancellationToken);
            abuseEventLogger.Record(HttpContext, "checkout_succeeded", "created", feature: request.PlanCode);
            return Ok(checkout);
        }
        catch (BillingGatewayException exception)
        {
            abuseEventLogger.Record(HttpContext, "checkout_failed", ((int)exception.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture), feature: request.PlanCode);
            return BillingProblem(exception);
        }
    }

    [HttpPost("checkout/finalize")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingCheckout)]
    public async Task<ActionResult<BillingCheckoutFinalizeResponse>> FinalizeCheckout(
        BillingCheckoutFinalizeRequest request,
        CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return BadRequest("Billing is disabled.");
        }

        if (!string.Equals(request.Provider, "stripe", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(request.Provider, "paypal", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest("Unsupported checkout provider.");
        }

        if (string.IsNullOrWhiteSpace(request.ProviderSessionId))
        {
            return BadRequest("Provider session id is required.");
        }

        try
        {
            var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
            var accountId = userProfileId.ToString(CultureInfo.InvariantCulture);
            var result = await billingGateway.FinalizeCheckoutSessionAsync(
                accountId,
                request,
                cancellationToken);
            if (result is { Fulfilled: true, CreditGrant: not null } &&
                string.Equals(result.CheckoutMode, "payment", StringComparison.OrdinalIgnoreCase))
            {
                var billingContact = await authService.GetBillingContactAsync(userProfileId, cancellationToken);
                await EnqueueAiCreditPurchaseEmailAsync(
                    userProfileId,
                    accountId,
                    billingContact,
                    result.CreditGrant,
                    $"checkout:{result.Provider}:{result.ProviderSessionId}",
                    cancellationToken);
            }
            return Ok(result);
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
    }

    [HttpPost("usage/ai-chat/quote")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingRefresh)]
    public async Task<ActionResult<BillingUsageQuoteResponse>> QuoteAiChatUsage(
        AiChatRequest request,
        CancellationToken cancellationToken)
    {
        if (!billingGateway.IsEnabled) return BadRequest("Usage estimates are unavailable on this server.");

        try
        {
            var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
            var accountId = userProfileId.ToString();
            await billingFeatureGate.EnsureWorkspaceAccessAllowedAsync(accountId, cancellationToken);
            await billingFeatureGate.EnsureAiAssistantAllowedAsync(accountId, cancellationToken);

            var estimate = aiUsageEstimator.Estimate(request);
            var usage = usageOptions.Value;
            var quote = await billingGateway.QuoteUsageAsync(
                accountId,
                new BillingUsageQuoteRequest(
                    usage.MeterCode,
                    usage.AiChatFeatureKey,
                    estimate.Credits,
                    estimate.EstimatedInputTokens,
                    estimate.EstimatedOutputTokens,
                    new Dictionary<string, object?>
                    {
                        ["message_count"] = request.Messages.Count,
                        ["workspace_id"] = request.WorkspaceId,
                        ["board_id"] = request.BoardId,
                        ["base_credits"] = estimate.Breakdown.BaseCredits,
                        ["fresh_input_tokens"] = estimate.Breakdown.FreshInputTokens,
                        ["cached_input_tokens"] = estimate.Breakdown.CachedInputTokens,
                        ["cached_input_weight"] = estimate.Breakdown.CachedInputWeight,
                        ["output_token_weight"] = estimate.Breakdown.OutputTokenWeight,
                        ["weighted_tokens"] = estimate.Breakdown.WeightedTokens,
                        ["weighted_token_unit"] = estimate.Breakdown.WeightedTokenUnit,
                        ["variable_credits"] = estimate.Breakdown.VariableCredits
                    }),
                cancellationToken);

            return Ok(quote with
            {
                Breakdown = new BillingUsageQuoteBreakdown(
                    estimate.Breakdown.BaseCredits,
                    estimate.Breakdown.FreshInputTokens,
                    estimate.Breakdown.CachedInputTokens,
                    estimate.Breakdown.EstimatedOutputTokens,
                    estimate.Breakdown.CachedInputWeight,
                    estimate.Breakdown.OutputTokenWeight,
                    estimate.Breakdown.WeightedTokens,
                    estimate.Breakdown.WeightedTokenUnit,
                    estimate.Breakdown.VariableCredits)
            });
        }
        catch (BillingFeatureDeniedException exception)
        {
            return PaymentRequired(exception);
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
    }

    [HttpPost("portal")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingCheckout)]
    public async Task<ActionResult<BillingPortalResponse>> CreatePortal(
        BillingPortalRequest request,
        CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return BadRequest("Billing is disabled.");
        }

        try
        {
            if (!BillingReturnDestinationPolicy.IsApproved(request.ReturnUrl, options.Value.ApprovedReturnDestinations))
                return BadRequest(new { code = "billing_return_url_invalid", error = "Return destination is not approved." });
            var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
            var accountId = userProfileId.ToString();
            var status = ManagementState(await billingGateway.GetStatusAsync(accountId, cancellationToken));
            if (status.ManagementMode is "app_store" or "play_store")
            {
                return Ok(new BillingPortalResponse(
                    null,
                    status.Provider,
                    status.ManagementMode,
                    status.ManagementMessage ?? "This subscription is managed by its original app store."));
            }

            return Ok(await billingGateway.CreatePortalSessionAsync(
                accountId,
                request,
                cancellationToken));
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
    }

    [HttpPost("lifecycle/sync")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingRefresh)]
    public async Task<ActionResult<BillingLifecycleSyncResponse>> SyncLifecycle(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return BadRequest("Billing is disabled.");
        }

        try
        {
            abuseEventLogger.Record(HttpContext, "billing_refresh_attempted", "forced", feature: "lifecycle_sync");
            var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
            var accountId = userProfileId.ToString(CultureInfo.InvariantCulture);
            var status = ManagementState(await billingGateway.GetStatusAsync(
                accountId,
                true,
                cancellationToken));
            var billingContact = await authService.GetBillingContactAsync(userProfileId, cancellationToken);
            await EnqueueSubscriptionCancelScheduledEmailAsync(
                userProfileId,
                accountId,
                billingContact,
                status,
                cancellationToken);

            return Ok(new BillingLifecycleSyncResponse(status));
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
    }

    [HttpPost("apple/purchase-context")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingCheckout)]
    public async Task<ActionResult<ApplePurchaseContext>> GetApplePurchaseContext(
        CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return BadRequest("Billing is disabled.");
        }

        try
        {
            var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
            return Ok(await billingGateway.GetApplePurchaseContextAsync(
                userProfileId.ToString(CultureInfo.InvariantCulture),
                cancellationToken));
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
    }

    [HttpPost("apple/transactions/resolve")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingAppleResolution)]
    public async Task<ActionResult<AppleTransactionResolution>> ResolveAppleTransaction(
        AppleSignedTransactionRequest request, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled) return BadRequest("Billing is disabled.");
        if (string.IsNullOrWhiteSpace(request.SignedTransactionInfo) || request.SignedTransactionInfo.Length > 65536)
            return BadRequest("A signed Apple transaction is required.");
        try
        {
            var id = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
            Response.Headers.CacheControl = "no-store";
            return Ok(await billingGateway.ResolveAppleTransactionAsync(id.ToString(CultureInfo.InvariantCulture),
                request.SignedTransactionInfo, cancellationToken));
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
    }

    [HttpPost("apple/subscriptions/recover")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingCheckout)]
    public Task<ActionResult<AppleTransactionVerifyResponse>> RecoverAppleSubscription(
        AppleSignedTransactionRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.SignedTransactionInfo) || request.SignedTransactionInfo.Length > 65536)
            return Task.FromResult<ActionResult<AppleTransactionVerifyResponse>>(BadRequest("A signed Apple transaction is required."));
        return VerifyAppleTransaction(new AppleTransactionVerifyRequest(request.SignedTransactionInfo, null)
            { RecoverSubscription = true }, cancellationToken);
    }

    [HttpPost("apple/transactions/apply-missed")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingCheckout)]
    public Task<ActionResult<AppleTransactionVerifyResponse>> ApplyMissedApplePurchase(
        AppleSignedTransactionRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.SignedTransactionInfo) || request.SignedTransactionInfo.Length > 65536)
            return Task.FromResult<ActionResult<AppleTransactionVerifyResponse>>(BadRequest("A signed Apple transaction is required."));
        return VerifyAppleTransaction(new AppleTransactionVerifyRequest(request.SignedTransactionInfo, null)
            { ApplyMissedPurchase = true }, cancellationToken);
    }

    [HttpPost("apple/transactions/verify")]
    public async Task<ActionResult<AppleTransactionVerifyResponse>> VerifyAppleTransaction(
        AppleTransactionVerifyRequest request,
        CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return BadRequest("Billing is disabled.");
        }

        if (string.IsNullOrWhiteSpace(request.SignedTransactionInfo) &&
            string.IsNullOrWhiteSpace(request.TransactionId))
        {
            return BadRequest("Either signedTransactionInfo or transactionId is required.");
        }

        try
        {
            var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
            var billingContact = await authService.GetBillingContactAsync(userProfileId, cancellationToken);
            var accountId = userProfileId.ToString(CultureInfo.InvariantCulture);
            var result = await billingGateway.VerifyAppleTransactionAsync(
                accountId,
                billingContact.Email,
                billingContact.DisplayName,
                request,
                cancellationToken);
            if (result is { Fulfilled: true, CreditGrant: not null })
            {
                await EnqueueAiCreditPurchaseEmailAsync(
                    userProfileId,
                    accountId,
                    billingContact,
                    result.CreditGrant,
                    $"apple:{result.TransactionId ?? result.OriginalTransactionId ?? result.PurchaseId?.ToString(CultureInfo.InvariantCulture) ?? result.ProductId ?? "unknown"}",
                    cancellationToken);
            }
            return Ok(result);
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
    }

    [HttpGet("google-play/catalog")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingCatalog)]
    public async Task<ActionResult<GooglePlayCatalog>> GetGooglePlayCatalog(
        CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return BadRequest("Billing is disabled.");
        }

        try
        {
            return Ok(await billingGateway.GetGooglePlayCatalogAsync(cancellationToken));
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
    }

    [HttpPost("google-play/purchase-context")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingCheckout)]
    public async Task<ActionResult<GooglePlayPurchaseContext>> GetGooglePlayPurchaseContext(
        CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return BadRequest("Billing is disabled.");
        }

        try
        {
            var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
            return Ok(await billingGateway.GetGooglePlayPurchaseContextAsync(
                userProfileId.ToString(CultureInfo.InvariantCulture),
                cancellationToken));
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
    }

    [HttpPost("google-play/purchases/verify")]
    [EnableRateLimiting(ApiRateLimitPolicies.BillingCheckout)]
    public async Task<ActionResult<GooglePlayPurchaseVerifyResponse>> VerifyGooglePlayPurchase(
        GooglePlayPurchaseVerifyRequest request,
        CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return BadRequest("Billing is disabled.");
        }

        var validationError = ValidateGooglePlayPurchase(request);
        if (validationError != null)
        {
            return BadRequest(new
            {
                code = "google_play_purchase_invalid",
                message = validationError
            });
        }

        try
        {
            var userProfileId = await workspaceProvisioningService.GetOrProvisionUserProfileIdAsync(cancellationToken);
            var billingContact = await authService.GetBillingContactAsync(userProfileId, cancellationToken);
            var accountId = userProfileId.ToString(CultureInfo.InvariantCulture);
            var result = await billingGateway.VerifyGooglePlayPurchaseAsync(
                accountId,
                billingContact.Email,
                billingContact.DisplayName,
                request,
                cancellationToken);
            if (result is { Fulfilled: true, CreditGrant: not null })
            {
                await EnqueueAiCreditPurchaseEmailAsync(
                    userProfileId,
                    accountId,
                    billingContact,
                    ToBillingCreditGrant(result.CreditGrant),
                    $"google_play:{result.PurchaseId?.ToString(CultureInfo.InvariantCulture) ?? result.SubscriptionId ?? result.ProductId}:{result.CreditGrant.Id}",
                    cancellationToken);
            }

            return Ok(result);
        }
        catch (BillingGatewayException exception)
        {
            return BillingProblem(exception);
        }
    }

    private static bool HasActivePaidSubscription(BillingStatus status) =>
        !string.IsNullOrWhiteSpace(status.PlanCode) &&
        !string.Equals(status.PlanCode, "free", StringComparison.OrdinalIgnoreCase) &&
        status.SubscriptionStatus is "active" or "trialing";

    private static string? ValidateGooglePlayPurchase(GooglePlayPurchaseVerifyRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.PurchaseToken) || request.PurchaseToken.Length > 4096)
        {
            return "A valid Google Play purchase token is required.";
        }

        if (string.IsNullOrWhiteSpace(request.ProductId) || request.ProductId.Length > 180)
        {
            return "A valid Google Play product id is required.";
        }

        return request.ProductType is "subscription" or "one_time"
            ? null
            : "Google Play productType must be 'subscription' or 'one_time'.";
    }

    private static BillingCreditGrantSummary ToBillingCreditGrant(GooglePlayCreditGrantSummary creditGrant) =>
        new(
            creditGrant.Id,
            creditGrant.ProductCode,
            creditGrant.PlanCode,
            creditGrant.MeterCode,
            creditGrant.GrantType,
            creditGrant.CreditsGranted,
            creditGrant.CreditsRemaining,
            SourceProvider: "google_play",
            CreatedAt: creditGrant.CreatedAt);

    private async Task<BillingPlan?> FindPlanAsync(string planCode, CancellationToken cancellationToken)
    {
        var plans = await billingGateway.GetPlansAsync(cancellationToken);
        return plans.FirstOrDefault(plan => string.Equals(plan.PlanCode, planCode, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsRecurringPlan(BillingPlan? plan)
        => plan?.BillingInterval is "month" or "year" or "usage";

    private static bool IsCreditTopUpPlan(BillingPlan? plan)
        => plan is not null && GetNumericFeature(plan.EffectiveFeatures, "usage.ai_credits.topup") > 0;

    private static int GetNumericFeature(IReadOnlyDictionary<string, object?>? features, string key)
    {
        if (features is null)
        {
            return 0;
        }

        if (!features.TryGetValue(key, out var value))
        {
            return 0;
        }

        return value switch
        {
            int number => number,
            long number => checked((int)number),
            double number => checked((int)Math.Floor(number)),
            decimal number => checked((int)Math.Floor(number)),
            System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.Number } number when number.TryGetInt32(out var parsed) => parsed,
            _ => 0
        };
    }

    public sealed record BillingOverviewResponse(
        IReadOnlyList<BillingPlan> Plans,
        BillingStatus Status,
        BillingEntitlements Entitlements,
        BillingUsageSummary? UsageSummary,
        Shared.Dto.AttachmentStorageUsageDto? StorageUsage = null,
        BillingAiCredits? AiCredits = null, bool BillingEnabled = true);

    private async Task EnqueueAiCreditPurchaseEmailAsync(
        int userProfileId,
        string accountId,
        BillingContactCandidate billingContact,
        BillingCreditGrantSummary? creditGrant,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (creditGrant is not { CreditsGranted: > 0 } ||
            !string.Equals(creditGrant.GrantType, "purchased_topup", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var creditBalances = await TryGetAiCreditBalancesAsync(accountId, cancellationToken);
        var templateData = new Dictionary<string, string?>
        {
            ["packName"] = CreditPackName(creditGrant),
            ["creditsGranted"] = creditGrant.CreditsGranted.ToString("N0", CultureInfo.InvariantCulture),
            ["grantedAt"] = FormatEmailDate(creditGrant.CreatedAt ?? DateTimeOffset.UtcNow),
            ["purchasedCreditBalance"] = creditBalances.PurchasedRemaining?.ToString("N0", CultureInfo.InvariantCulture),
            ["totalCreditsAvailable"] = creditBalances.TotalRemaining?.ToString("N0", CultureInfo.InvariantCulture)
        };

        try
        {
            await transactionalEmailOutbox.EnqueueOnceAsync(
                new TransactionalEmailRequest(
                    TransactionalEmailTemplate.AiCreditsPurchased,
                    billingContact.Email,
                    billingContact.DisplayName,
                    userProfileId,
                    NormalizeEmailCorrelationId(correlationId),
                    templateData) { UsesManagedCatalog = options.Value.Catalog is not null },
                cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "Failed to enqueue AI credit purchase email. CreditGrantId={CreditGrantId}; ErrorType={ErrorType}",
                creditGrant.Id,
                exception.GetType().FullName);
        }
    }

    private async Task<(int? PurchasedRemaining, int? TotalRemaining)> TryGetAiCreditBalancesAsync(
        string accountId,
        CancellationToken cancellationToken)
    {
        BillingUsageSummary? summary = null;
        try
        {
            summary = await billingGateway.GetUsageSummaryAsync(accountId, usageOptions.Value.MeterCode, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, null);
        }

        var purchasedRemaining = summary.Breakdown?.PurchasedTopUp.RemainingAmount;
        try
        {
            var entitlements = await billingGateway.GetEntitlementsAsync(accountId, cancellationToken);
            return (purchasedRemaining, BillingAiCreditNormalizer.Normalize(entitlements, summary).TotalRemaining);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return (purchasedRemaining, null);
        }
    }

    private async Task EnqueueSubscriptionCancelScheduledEmailAsync(
        int userProfileId,
        string accountId,
        BillingContactCandidate billingContact,
        BillingStatus status,
        CancellationToken cancellationToken)
    {
        if (!ShouldSendSubscriptionCancelScheduled(status))
        {
            return;
        }

        var currentPeriodEnd = status.CurrentPeriodEnd!.Value;
        var templateData = new Dictionary<string, string?>
        {
            ["planName"] = PlanDisplayName(status.PlanCode),
            ["providerName"] = ProviderDisplayName(status.Provider),
            ["accessThrough"] = FormatEmailDate(currentPeriodEnd)
        };

        try
        {
            await transactionalEmailOutbox.EnqueueOnceAsync(
                new TransactionalEmailRequest(
                    TransactionalEmailTemplate.SubscriptionCancelScheduled,
                    billingContact.Email,
                    billingContact.DisplayName,
                    userProfileId,
                    NormalizeEmailCorrelationId($"subscription_cancel_scheduled:{accountId}:{status.Provider ?? "unknown"}:{status.PlanCode ?? "unknown"}:{currentPeriodEnd.ToUniversalTime():O}"),
                    templateData) { UsesManagedCatalog = options.Value.Catalog is not null },
                cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "Failed to enqueue subscription cancellation scheduled email. PlanCode={PlanCode}; ErrorType={ErrorType}",
                status.PlanCode,
                exception.GetType().FullName);
        }
    }

    private string CreditPackName(BillingCreditGrantSummary creditGrant)
    {
        return (options.Value.Catalog is null ? null : creditGrant.PlanCode) switch
        {
            "ai_credits_500" => "500 AI credits",
            "ai_credits_1500" => "1,500 AI credits",
            _ => $"{creditGrant.CreditsGranted.ToString("N0", CultureInfo.InvariantCulture)} AI credits"
        };
    }

    private static bool ShouldSendSubscriptionCancelScheduled(BillingStatus status) =>
        status.CancelAtPeriodEnd &&
        status.CurrentPeriodEnd is DateTimeOffset currentPeriodEnd &&
        currentPeriodEnd > DateTimeOffset.UtcNow &&
        !string.IsNullOrWhiteSpace(status.Provider) &&
        !string.Equals(status.PlanCode, "free", StringComparison.OrdinalIgnoreCase) &&
        status.SubscriptionStatus is "active" or "trialing" or "past_due";

    private BillingStatus ManagementState(BillingStatus status) =>
        BillingManagementState.Apply(status, options.Value.Catalog is not null);

    private string PlanDisplayName(string? planCode)
    {
        if (options.Value.Catalog is null) return BillingManagementState.IndependentPlanLabel(planCode);
        return planCode switch
        {
            "personal_monthly" => "Personal Monthly",
            "pro_monthly" => "Pro Monthly",
            "free" => "Free Cloud",
            null or "" => "Personal Monthly",
            _ => planCode.Replace('_', ' ')
        };
    }

    private static string ProviderDisplayName(string? provider)
    {
        return provider?.ToLowerInvariant() switch
        {
            "apple" => "Apple App Store",
            "google_play" => "Google Play",
            "stripe" => "Stripe",
            "paypal" => "PayPal",
            null or "" => "your billing provider",
            _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(provider.Replace('_', ' '))
        };
    }

    private static string FormatEmailDate(DateTimeOffset value)
    {
        return value.ToUniversalTime().ToString("MMM d, yyyy 'at' h:mm tt 'UTC'", CultureInfo.InvariantCulture);
    }

    private static string NormalizeEmailCorrelationId(string value)
    {
        value = string.IsNullOrWhiteSpace(value) ? $"ai-credit:{Guid.NewGuid():N}" : value.Trim();
        return value.Length <= 120 ? value : value[..120];
    }
}
