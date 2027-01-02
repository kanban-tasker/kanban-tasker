using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Application.Billing;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Billing;

public sealed partial class RemoteBillingGateway(
    HttpClient httpClient,
    IOptions<BillingOptions> options,
    IMemoryCache cache,
    ILogger<RemoteBillingGateway> logger,
    IBillingCacheGenerationRepository cacheGenerations,
    IBillingReadCache? sharedReads = null,
    TimeProvider? clock = null,
    ILoggerFactory? admissionLoggerFactory = null) : IBillingGateway
{
    // Keep existing hosted keys intact. Shared reads for independent products must not
    // survive switching the deployment to a different catalog.
    private string CachePrefix => _options is { Catalog: null, ProductCode: { } product }
        ? $"product:{product}:" : "";
    private static readonly ConditionalWeakTable<IMemoryCache, BillingServiceTokens> TokenCaches = new();
    private BillingServiceTokens Tokens => TokenCaches.GetValue(cache, value => new BillingServiceTokens(value, _clock));
    private static readonly ConditionalWeakTable<IMemoryCache, BillingRequestBudget> RequestBudgets = new();
    private const string WorkspaceAccessFeature = "workspace_access";
    private const string AiAssistantFeature = "ai_assistant";
    private const string MaxWorkspacesFeature = "max_workspaces";
    private const string MaxBoardsFeature = "max_boards";
    private const string MaxTasksFeature = "max_tasks";
    private const string MaxListsFeature = "max_lists";
    private const string MaxListItemsFeature = "max_list_items";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private readonly BillingOptions _options = options.Value;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private static readonly ConditionalWeakTable<IMemoryCache, BillingReadCache> ReadCaches = new();
    private BillingReadCache Reads => ReadCaches.GetValue(cache, value => new BillingReadCache(value));
    private BillingAccountReadCache AccountReads => new(sharedReads ?? Reads, cacheGenerations, logger);

    public bool IsEnabled => _options.Enabled;
    public bool UsesManagedCatalog => _options.Catalog is not null;

    public async Task CheckAvailabilityAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "/internal/plans", null, ct, diagnostic: true);
        _ = await ReadAsync<PlansResponse>(response, ct);
    }

    public void ClearCachedAccount(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return;
        }

        ClearBillingCache(accountId);
    }

    public async Task<IReadOnlyList<BillingPlan>> GetPlansAsync(CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
        {
            return [];
        }

        var plans = await GetCachedSingleFlightAsync<IReadOnlyList<BillingPlan>>(
            CachePrefix + "billing-plans",
            _options.PlanCacheTtl,
            async () =>
            {
                var response = await SendAsync(HttpMethod.Get, "/internal/plans", null, CancellationToken.None);
                var payload = await ReadAsync<PlansResponse>(response, CancellationToken.None);
                return payload.Plans.Select(NormalizePlan).ToList();
            },
            cancellationToken);
        return _options.IndependentAttachments is { } policy ? plans.Select(policy.Apply).ToArray() : plans;
    }

    public async Task<BillingStatus> GetStatusAsync(string accountId, CancellationToken cancellationToken = default)
        => await GetStatusAsync(accountId, false, cancellationToken);

    public async Task<BillingStatus> GetStatusAsync(
        string accountId,
        bool forceRefresh,
        CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
        {
            return new BillingStatus(
                "kanban_tasker",
                accountId,
                null,
                "disabled",
                null,
                false,
                null,
                "disabled",
                "Billing is disabled; local/open workspace access is available.");
        }

        return await ReadAccountAsync(
            accountId, StatusCacheKey(accountId),
            _options.StatusCacheTtl,
            async authentication =>
            {
                var response = await SendAsync(
                    HttpMethod.Get,
                    $"/internal/billing-status/{Uri.EscapeDataString(accountId)}",
                    null,
                    CancellationToken.None, authentication: authentication);
                return await ReadAsync<BillingStatus>(response, CancellationToken.None);
            },
            cancellationToken, forceRefresh);
    }

    public async Task<BillingEntitlements> GetEntitlementsAsync(string accountId, CancellationToken cancellationToken = default)
        => await GetEntitlementsAsync(accountId, false, cancellationToken);

    public async Task<BillingEntitlements> GetEntitlementsAsync(
        string accountId,
        bool forceRefresh,
        CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
        {
            return await new NullBillingGateway().GetEntitlementsAsync(accountId, cancellationToken);
        }

        var access = await ReadAccountAsync(
            accountId, EntitlementsCacheKey(accountId),
            _options.EntitlementCacheTtl,
            async authentication =>
            {
                var response = await SendAsync(
                    HttpMethod.Get,
                    $"/internal/entitlements/{Uri.EscapeDataString(accountId)}",
                    null,
                    CancellationToken.None, authentication: authentication);
                var entitlements = await ReadAsync<BillingEntitlements>(response, CancellationToken.None);
                return NormalizeEntitlements(entitlements, _options.Catalog);
            },
            cancellationToken, forceRefresh, CachePrefix + $"billing-usage-summary:{accountId}:");
        return _options.IndependentAttachments?.Apply(access) ?? access;
    }

    public async Task<BillingCheckoutResponse> CreateCheckoutSessionAsync(
        string accountId,
        string email,
        string displayName,
        BillingCheckoutRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateReturnDestination(request.SuccessUrl);
        ValidateReturnDestination(request.CancelUrl);
        var payload = new
        {
            accountId,
            accountType = "user",
            email,
            displayName,
            planCode = request.PlanCode,
            // Correlation and fulfillment use a Stripe session in independent builds.
            // Never follow a changed product default between listing and dispatch.
            provider = _options.Catalog is null ? "stripe" : null,
            successUrl = request.SuccessUrl,
            cancelUrl = request.CancelUrl
        };
        var response = await SendAsync(HttpMethod.Post, "/internal/checkout-session", payload, cancellationToken);
        return await ReadAsync<BillingCheckoutResponse>(response, cancellationToken);
    }

    public async Task<BillingCheckoutFinalizeResponse> FinalizeCheckoutSessionAsync(
        string accountId,
        BillingCheckoutFinalizeRequest request,
        CancellationToken cancellationToken = default)
    {
        var payload = new
        {
            provider = request.Provider,
            providerSessionId = request.ProviderSessionId,
            accountId,
            accountType = "user"
        };
        var result = await SendMutationAsync<BillingCheckoutFinalizeResponse>(accountId, BillingCacheMutationKind.Checkout,
            HttpMethod.Post, "/internal/checkout-session/finalize", payload, cancellationToken);
        ClearBillingCache(accountId);
        return result;
    }

    public async Task<BillingPortalResponse> CreatePortalSessionAsync(
        string accountId,
        BillingPortalRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateReturnDestination(request.ReturnUrl);
        var payload = new
        {
            accountId,
            accountType = "user",
            returnUrl = request.ReturnUrl
        };
        var response = await SendAsync(HttpMethod.Post, "/internal/portal-session", payload, cancellationToken);
        return await ReadAsync<BillingPortalResponse>(response, cancellationToken);
    }

    public async Task UpdateAccountContactAsync(
        string accountId,
        string email,
        string displayName,
        CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
        {
            return;
        }

        var payload = new
        {
            accountId,
            accountType = "user",
            email,
            displayName
        };
        await SendVoidMutationAsync(accountId, BillingCacheMutationKind.Contact,
            HttpMethod.Patch,
            $"/internal/accounts/{Uri.EscapeDataString(accountId)}/contact",
            payload,
            cancellationToken);
        ClearBillingCache(accountId);
    }

    public async Task<BillingUsageQuoteResponse> QuoteUsageAsync(
        string accountId,
        BillingUsageQuoteRequest request,
        CancellationToken cancellationToken = default)
    {
        var payload = new
        {
            accountId,
            accountType = "user",
            meterCode = request.MeterCode,
            featureKey = request.FeatureKey,
            quantity = request.Quantity,
            estimatedInputTokens = request.EstimatedInputTokens,
            estimatedOutputTokens = request.EstimatedOutputTokens,
            metadata = request.Metadata
        };
        var response = await SendAsync(HttpMethod.Post, "/internal/usage/quote", payload, cancellationToken);
        return await ReadAsync<BillingUsageQuoteResponse>(response, cancellationToken);
    }

    public async Task<BillingUsageReserveResponse> ReserveUsageAsync(
        string accountId,
        BillingUsageReserveRequest request,
        CancellationToken cancellationToken = default)
    {
        var payload = new
        {
            accountId,
            accountType = "user",
            meterCode = request.MeterCode,
            featureKey = request.FeatureKey,
            quantity = request.Quantity,
            idempotencyKey = request.IdempotencyKey,
            estimatedInputTokens = request.EstimatedInputTokens,
            estimatedOutputTokens = request.EstimatedOutputTokens,
            metadata = request.Metadata
        };
        var result = await SendMutationAsync<BillingUsageReserveResponse>(accountId, BillingCacheMutationKind.Reserve,
            HttpMethod.Post, "/internal/usage/reserve", payload, cancellationToken);
        ClearUsageSummaryCache(accountId);
        return result;
    }

    public async Task<BillingUsageCommitResponse> CommitUsageAsync(
        BillingUsageCommitRequest request,
        CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(HttpMethod.Post, "/internal/usage/commit", request, cancellationToken);
        var result = await ReadAsync<BillingUsageCommitResponse>(response, cancellationToken);
        ClearUsageSummaryCache();
        return result;
    }

    public async Task ReleaseUsageAsync(
        BillingUsageReleaseRequest request,
        CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Post, "/internal/usage/release", request, cancellationToken);
        ClearUsageSummaryCache();
    }

    public async Task<BillingUsageSummary> GetUsageSummaryAsync(
        string accountId,
        string? meterCode = null,
        CancellationToken cancellationToken = default)
    {
        var query = string.IsNullOrWhiteSpace(meterCode)
            ? string.Empty
            : $"?meterCode={Uri.EscapeDataString(meterCode)}";
        var cacheKey = UsageSummaryCacheKey(accountId, meterCode);
        return await ReadAccountAsync(
            accountId, cacheKey,
            _options.UsageSummaryCacheTtl,
            async authentication =>
            {
                var response = await SendAsync(
                    HttpMethod.Get,
                    $"/internal/usage/summary/{Uri.EscapeDataString(accountId)}{query}",
                    null,
                    CancellationToken.None, authentication: authentication);
                return await ReadAsync<BillingUsageSummary>(response, CancellationToken.None);
            },
            cancellationToken, includeUsageGeneration: true);
    }

    public async Task<AppleTransactionResolution> ResolveAppleTransactionAsync(string accountId, string signedTransactionInfo,
        CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Post, "/internal/apple/transactions/resolve",
            new { accountId, signedTransactionInfo }, cancellationToken);
        var result = await ReadAsync<AppleTransactionResolution>(response, cancellationToken);
        ValidateAppleResolution(accountId, result);
        return result;
    }

    public async Task<AppleTransactionVerifyResponse> VerifyAppleTransactionAsync(
        string accountId,
        string email,
        string displayName,
        AppleTransactionVerifyRequest request,
        CancellationToken cancellationToken = default)
    {
        var payload = new
        {
            accountId,
            accountType = "user",
            email,
            displayName,
            signedTransactionInfo = request.SignedTransactionInfo,
            transactionId = request.TransactionId
        };
        object command = request.ApplyMissedPurchase
            ? new { accountId, accountType = "user", email, displayName, signedTransactionInfo = request.SignedTransactionInfo, applyMissedPurchase = true }
            : request.RecoverSubscription
            ? new { accountId, accountType = "user", email, displayName, signedTransactionInfo = request.SignedTransactionInfo, recoverSubscription = true }
            : payload;
        var result = await SendMutationAsync<AppleTransactionVerifyResponse>(accountId, BillingCacheMutationKind.Apple,
            HttpMethod.Post, "/internal/apple/transactions/verify", command, cancellationToken);
        ClearBillingCache(accountId);
        return result;
    }

    public async Task<ApplePurchaseContext> GetApplePurchaseContextAsync(
        string accountId,
        CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(
            HttpMethod.Post,
            "/internal/apple/purchase-context",
            new
            {
                accountId,
                accountType = "user"
            },
            cancellationToken);
        var context = await ReadAsync<ApplePurchaseContext>(response, cancellationToken);
        return ValidateApplePurchaseContext(accountId, context);
    }

    public async Task<GooglePlayCatalog> GetGooglePlayCatalogAsync(
        CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(
            HttpMethod.Get,
            "/internal/google-play/catalog",
            null,
            cancellationToken);
        return await ReadAsync<GooglePlayCatalog>(response, cancellationToken);
    }

    public async Task<GooglePlayPurchaseContext> GetGooglePlayPurchaseContextAsync(
        string accountId,
        CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(
            HttpMethod.Post,
            "/internal/google-play/purchase-context",
            new
            {
                accountId,
                accountType = "user"
            },
            cancellationToken);
        return await ReadAsync<GooglePlayPurchaseContext>(response, cancellationToken);
    }

    public async Task<GooglePlayPurchaseVerifyResponse> VerifyGooglePlayPurchaseAsync(
        string accountId,
        string email,
        string displayName,
        GooglePlayPurchaseVerifyRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = await SendMutationAsync<GooglePlayPurchaseVerifyResponse>(accountId, BillingCacheMutationKind.GooglePlay,
            HttpMethod.Post,
            "/internal/google-play/purchases/verify",
            new
            {
                accountId,
                accountType = "user",
                email,
                displayName,
                purchaseToken = request.PurchaseToken,
                productId = request.ProductId,
                productType = request.ProductType
            },
            cancellationToken);
        ClearBillingCache(accountId);
        return result;
    }

    public async Task<BillingAccountDeletionResultDto> DeleteAccountAsync(
        string accountId,
        BillingAccountDeletionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
        {
            return await new NullBillingGateway().DeleteAccountAsync(accountId, request, cancellationToken);
        }

        var result = await SendMutationAsync<BillingAccountDeletionResultDto>(accountId, BillingCacheMutationKind.Deletion,
            HttpMethod.Post,
            $"/internal/accounts/{Uri.EscapeDataString(accountId)}/deletion",
            request,
            cancellationToken);
        ClearBillingCache(accountId);
        return result;
    }

    private void ClearBillingCache(string accountId)
    {
        Reads.InvalidatePrefix(StatusCacheKey(accountId) + ":");
        Reads.InvalidatePrefix(EntitlementsCacheKey(accountId) + ":");
        ClearUsageSummaryCache(accountId);
    }

    private void ClearUsageSummaryCache(string? accountId = null)
    {
        var prefix = string.IsNullOrWhiteSpace(accountId)
            ? null
            : CachePrefix + $"billing-usage-summary:{accountId}:";

        Reads.InvalidatePrefix(prefix ?? CachePrefix + "billing-usage-summary:");
    }

    private string StatusCacheKey(string accountId) => CachePrefix + $"billing-status:{accountId}";

    private string EntitlementsCacheKey(string accountId) => CachePrefix + $"billing-entitlements:{accountId}";

    private string UsageSummaryCacheKey(string accountId, string? meterCode) =>
        string.IsNullOrWhiteSpace(meterCode)
            ? CachePrefix + $"billing-usage-summary:{accountId}:default"
            : CachePrefix + $"billing-usage-summary:{accountId}:{meterCode.Trim().ToLowerInvariant()}";

    private Task<T> GetCachedSingleFlightAsync<T>(
        string cacheKey,
        TimeSpan ttl,
        Func<Task<T>> factory,
        CancellationToken cancellationToken,
        bool forceRefresh = false,
        string? refreshInvalidationPrefix = null) =>
        Reads.ReadAsync(cacheKey, ttl, factory, cancellationToken, forceRefresh, refreshInvalidationPrefix);

    private Task<T> ReadAccountAsync<T>(string accountId, string key, TimeSpan ttl,
        Func<BillingReadAuthentication?, Task<T>> factory, CancellationToken cancellationToken,
        bool forceRefresh = false, string? refreshInvalidationPrefix = null, bool includeUsageGeneration = false)
    {
        BillingReadAuthentication? authentication = null;
        return AccountReads.ReadAsync(accountId, key, ttl, () => factory(authentication), cancellationToken,
            forceRefresh, refreshInvalidationPrefix, includeUsageGeneration,
            async () => authentication = await PrepareReadAuthenticationAsync(),
            retryUsageSupersession: includeUsageGeneration);
    }

    private async Task<BillingReadAuthentication> PrepareReadAuthenticationAsync()
    {
        using var permit = RequestBudgets.GetValue(cache, _ => new BillingRequestBudget(_options,
                BillingAdmissionDiagnostic.CreateLogger(admissionLoggerFactory)))
            .Enter(diagnostic: false, CancellationToken.None, BillingRequestWork.Preparing);
        var startedAt = _clock.GetTimestamp();
        var timeout = NormalizeTimeout(_options.RequestTimeout);
        var outcome = "unknown";
        string? problemCode = null;

        try
        {
            // Keep admission until the actual shared token flight finishes, even
            // if the account-read waiter has already cancelled.
            var token = await GetAccessTokenAsync(CancellationToken.None);
            outcome = "success";
            return new(token, timeout, _clock, startedAt);
        }
        catch (BillingGatewayException exception)
        {
            problemCode = exception.Code;
            outcome = ClassifyOutcome(exception.StatusCode, problemCode);
            throw;
        }
        catch (Exception exception) when (exception is OperationCanceledException or TimeoutException)
        {
            outcome = "timeout";
            problemCode = "billing_request_timeout";
            throw new BillingGatewayException(HttpStatusCode.GatewayTimeout, "Billing request timed out.",
                "Billing did not respond before the configured timeout.", null, null, problemCode);
        }
        catch (HttpRequestException)
        {
            outcome = "unavailable";
            problemCode = "billing_service_unavailable";
            throw new BillingGatewayException(HttpStatusCode.ServiceUnavailable, "Billing is temporarily unavailable.",
                "Kanban Tasker could not reach Billing. Please try again later.", null, null, problemCode);
        }
        finally
        {
            SafeTelemetry.RecordBilling("token", outcome, _clock.GetElapsedTime(startedAt), problemCode);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken cancellationToken,
        bool diagnostic = false,
        BillingReadAuthentication? authentication = null)
    {
        using var permit = RequestBudgets.GetValue(cache, _ => new BillingRequestBudget(_options,
                BillingAdmissionDiagnostic.CreateLogger(admissionLoggerFactory)))
            .Enter(diagnostic, cancellationToken);
        var timeout = authentication?.RemainingTimeout ?? NormalizeTimeout(_options.RequestTimeout);
        var operation = ClassifyOperation(path);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeout == TimeSpan.Zero) await timeoutSource.CancelAsync();
        else timeoutSource.CancelAfter(timeout);
        var requestCancellationToken = timeoutSource.Token;
        var stopwatch = Stopwatch.StartNew();
        var outcome = "unknown";
        var phase = "token_acquisition";
        string? problemCode = null;

        try
        {
            requestCancellationToken.ThrowIfCancellationRequested();
            var token = authentication?.Token ?? (diagnostic
                ? await GetDiagnosticTokenAsync(requestCancellationToken)
                : await GetAccessTokenAsync(requestCancellationToken));
            using var request = new HttpRequestMessage(method, new Uri(new Uri(_options.BaseUrl), path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (_options is { Catalog: null, ProductCode: { } product })
                request.Headers.Add("X-Billing-Expected-Product", product);
            if (body != null)
            {
                request.Content = JsonContent.Create(body, options: JsonOptions);
            }

            phase = "billing_http";
            var response = await BillingHttpTransport.SendAsync(httpClient, request,
                _options.MaximumResponseBytes, requestCancellationToken);
            phase = "response_processing";
            LogSlowRequest(method, operation, stopwatch.Elapsed, response.StatusCode);
            if (!response.IsSuccessStatusCode)
            {
                if (diagnostic)
                {
                    var status = response.StatusCode;
                    response.Dispose();
                    throw new HttpRequestException("Dependency check failed.", null, status);
                }
                using (response)
                {
                    var failure = await CreateBillingFailureAsync(response, method, operation, requestCancellationToken);
                    problemCode = failure.Code;
                    outcome = ClassifyOutcome(response.StatusCode, problemCode);
                    throw failure;
                }
            }

            outcome = ClassifyOutcome(response.StatusCode, problemCode);
            return response;
        }
        catch (Exception exception) when (IsRequestTimeout(exception, cancellationToken, requestCancellationToken))
        {
            outcome = "timeout";
            problemCode = "billing_request_timeout";
            logger.LogWarning(
                "Billing API request timed out. Method={Method}; Operation={Operation}; Phase={Phase}; DurationMs={DurationMs}; TimeoutMs={TimeoutMs}",
                method.Method,
                operation,
                phase,
                stopwatch.ElapsedMilliseconds,
                timeout.TotalMilliseconds);

            throw new BillingGatewayException(
                HttpStatusCode.GatewayTimeout,
                "Billing request timed out.",
                "Billing did not respond before the configured timeout.",
                null,
                null,
                "billing_request_timeout");
        }
        catch (BillingGatewayException ex)
        {
            problemCode = ex.Code;
            if (outcome == "unknown")
            {
                outcome = ClassifyOutcome(ex.StatusCode, problemCode);
            }
            throw;
        }
        catch (HttpRequestException) when (!diagnostic)
        {
            outcome = "unavailable";
            problemCode = "billing_service_unavailable";
            logger.LogWarning(
                "Billing API transport failed. Method={Method}; Operation={Operation}; DurationMs={DurationMs}; ErrorType=HttpRequestException",
                method.Method,
                operation,
                stopwatch.ElapsedMilliseconds);
            throw new BillingGatewayException(
                HttpStatusCode.ServiceUnavailable,
                "Billing is temporarily unavailable.",
                "Kanban Tasker could not reach the Billing service. Try again shortly.",
                null,
                null,
                "billing_service_unavailable");
        }
        finally
        {
            SafeTelemetry.RecordBilling(operation, outcome, stopwatch.Elapsed, problemCode);
        }
    }

    private void LogSlowRequest(HttpMethod method, string operation, TimeSpan elapsed, HttpStatusCode statusCode)
    {
        var threshold = NormalizeSlowThreshold(_options.SlowRequestThreshold);
        if (elapsed < threshold)
        {
            return;
        }

        logger.LogWarning(
            "Billing API request was slow. Method={Method}; Operation={Operation}; StatusCode={StatusCode}; DurationMs={DurationMs}; SlowThresholdMs={SlowThresholdMs}",
            method.Method,
            operation,
            (int)statusCode,
            elapsed.TotalMilliseconds,
            threshold.TotalMilliseconds);
    }

    private static TimeSpan NormalizeTimeout(TimeSpan timeout) =>
        timeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(12) : timeout;

    private static bool IsRequestTimeout(
        Exception exception,
        CancellationToken callerCancellationToken,
        CancellationToken requestCancellationToken) =>
        !callerCancellationToken.IsCancellationRequested &&
        (exception is TimeoutException ||
         exception is OperationCanceledException && requestCancellationToken.IsCancellationRequested);

    private static TimeSpan NormalizeSlowThreshold(TimeSpan threshold) =>
        threshold <= TimeSpan.Zero ? TimeSpan.FromSeconds(2) : threshold;

    private async Task<BillingGatewayException> CreateBillingFailureAsync(
        HttpResponseMessage response,
        HttpMethod method,
        string operation,
        CancellationToken cancellationToken)
    {
        var rawBody = response.Content is null
            ? null
            : await response.Content.ReadAsStringAsync(cancellationToken);
        var problem = TryReadProblem(rawBody);
        var title = problem?.Title ?? response.ReasonPhrase ?? "Billing request failed";
        var detail = problem?.Detail ?? $"Billing returned {(int)response.StatusCode}.";
        var traceId = problem?.TraceId;

        logger.LogWarning(
            "Billing API request failed. Method={Method}; Operation={Operation}; StatusCode={StatusCode}; UpstreamTraceId={UpstreamTraceId}; ErrorCode={ErrorCode}",
            method.Method,
            operation,
            (int)response.StatusCode,
            traceId,
            problem?.Code);

        return new BillingGatewayException(response.StatusCode, title, detail, traceId, rawBody, problem?.Code, GetRetryAfter(response));
    }

    private static TimeSpan? GetRetryAfter(HttpResponseMessage response)
    {
        var delay = response.Headers.RetryAfter?.Delta
            ?? (response.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : (TimeSpan?)null);
        if (response.StatusCode != HttpStatusCode.TooManyRequests) return delay;
        return TimeSpan.FromSeconds(Math.Clamp(delay?.TotalSeconds ?? 60, 1, 60));
    }

    private void ValidateReturnDestination(string value)
    {
        if (!BillingReturnDestinationPolicy.IsApproved(value, _options.ApprovedReturnDestinations))
            throw new BillingGatewayException(HttpStatusCode.BadRequest, "Invalid return destination",
                "Return destination is not approved for this environment.", null, null, "billing_return_url_invalid");
    }

    internal static string ClassifyOperation(string path)
    {
        if (path.Equals("/internal/plans", StringComparison.Ordinal)) return "plans";
        if (path.StartsWith("/internal/billing-status/", StringComparison.Ordinal)) return "status";
        if (path.StartsWith("/internal/entitlements/", StringComparison.Ordinal)) return "entitlements";
        if (path.Equals("/internal/checkout-session", StringComparison.Ordinal)) return "checkout.create";
        if (path.Equals("/internal/checkout-session/finalize", StringComparison.Ordinal)) return "checkout.finalize";
        if (path.Equals("/internal/portal-session", StringComparison.Ordinal)) return "portal.create";
        if (path.StartsWith("/internal/accounts/", StringComparison.Ordinal) &&
            path.EndsWith("/contact", StringComparison.Ordinal)) return "account.contact";
        if (path.StartsWith("/internal/accounts/", StringComparison.Ordinal))
        {
            // Receipt-tracked writes use the account route too. Only emit bounded operation names.
            if (path.EndsWith("/deletion", StringComparison.Ordinal)) return "account.delete";
            if (!path.Contains("/mutations/", StringComparison.Ordinal)) return "other";
            return path[(path.LastIndexOf('/') + 1)..] switch
            {
                "GooglePlay" => "google_play.verify",
                "Apple" => "apple.verify",
                "Checkout" => "checkout.finalize",
                "Reserve" => "usage.reserve",
                "Commit" => "usage.commit",
                "Release" => "usage.release",
                "Contact" => "account.contact",
                "reconcile" => "mutation.reconcile",
                _ => "other"
            };
        }
        if (path.Equals("/internal/usage/quote", StringComparison.Ordinal)) return "usage.quote";
        if (path.Equals("/internal/usage/reserve", StringComparison.Ordinal)) return "usage.reserve";
        if (path.Equals("/internal/usage/commit", StringComparison.Ordinal)) return "usage.commit";
        if (path.Equals("/internal/usage/release", StringComparison.Ordinal)) return "usage.release";
        if (path.StartsWith("/internal/usage/summary/", StringComparison.Ordinal)) return "usage.summary";
        if (path.Contains("/apple/", StringComparison.Ordinal)) return "apple.verify";
        if (path.Equals("/internal/google-play/catalog", StringComparison.Ordinal)) return "google_play.catalog";
        if (path.Equals("/internal/google-play/purchase-context", StringComparison.Ordinal)) return "google_play.purchase_context";
        if (path.Equals("/internal/google-play/purchases/verify", StringComparison.Ordinal)) return "google_play.verify";
        if (path.Contains("/events/", StringComparison.Ordinal)) return "events.subscribe";
        return "other";
    }

    internal static string ClassifyOutcome(HttpStatusCode statusCode, string? problemCode)
    {
        var code = (int)statusCode;
        if (code is >= 200 and < 400) return "success";
        if (problemCode == "billing_service_auth_unavailable") return "auth_failure";
        if (statusCode is HttpStatusCode.Unauthorized) return "auth_failure";
        if (statusCode is HttpStatusCode.Forbidden &&
            (string.IsNullOrWhiteSpace(problemCode) ||
             problemCode.Equals("billing_service_scope_missing", StringComparison.Ordinal)))
        {
            return "auth_failure";
        }
        if (code >= 500) return "server_error";
        return "client_error";
    }

    private static BillingProblemDetails? TryReadProblem(string? rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<BillingProblemDetails>(rawBody, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private Task<string> GetAccessTokenAsync(CancellationToken ct) => Tokens.GetAsync(RequestTokenAsync, ct);

    private Task<string> GetDiagnosticTokenAsync(CancellationToken ct) => Tokens.GetDiagnosticAsync(RequestTokenAsync, ct);

    internal Task RefreshActiveTokenAsync(CancellationToken ct) =>
        IsEnabled && _options.RefreshServiceTokenAhead
            ? Tokens.RefreshIfDueAsync(RequestTokenAsync, () => RequestBudgets.GetValue(cache,
                _ => new BillingRequestBudget(_options, BillingAdmissionDiagnostic.CreateLogger(admissionLoggerFactory)))
                .TryEnterRefresh(), ct)
            : Task.CompletedTask;

    private Task<TokenResponse> RequestTokenAsync(bool diagnostic, CancellationToken ct) =>
        _options.AuthProvider.Equals("entra", StringComparison.OrdinalIgnoreCase)
            ? GetEntraClientCredentialsTokenAsync(ct, diagnostic)
            : GetLocalClientCredentialsTokenAsync(ct, diagnostic);

    private async Task<TokenResponse> GetLocalClientCredentialsTokenAsync(CancellationToken cancellationToken, bool diagnostic)
    {
        EnsureLocalBillingConfiguration();

        var tokenUrl = _options.TokenUrl;
        if (string.IsNullOrWhiteSpace(tokenUrl))
        {
            tokenUrl = new Uri(new Uri(_options.BaseUrl), "/oauth/token").ToString();
        }

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = _options.ClientId,
            ["client_secret"] = _options.ClientSecret,
            ["scope"] = _options.Scope
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, tokenUrl) { Content = content };
        using var response = await BillingHttpTransport.SendTokenAsync(httpClient, request,
            _options.MaximumResponseBytes, NormalizeTimeout(_options.RequestTimeout), cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            if (diagnostic)
                throw new HttpRequestException("Dependency authentication failed.", null, response.StatusCode);
            await ThrowBillingTokenFailureAsync(response, cancellationToken);
        }
        return await ReadAsync<TokenResponse>(response, cancellationToken);
    }

    private async Task<TokenResponse> GetEntraClientCredentialsTokenAsync(CancellationToken cancellationToken, bool diagnostic)
    {
        EnsureEntraBillingConfiguration();

        if (string.IsNullOrWhiteSpace(_options.EntraTenantId))
        {
            throw new InvalidOperationException("Billing EntraTenantId is required for Entra billing auth.");
        }

        var tokenUrl = $"https://login.microsoftonline.com/{_options.EntraTenantId}/oauth2/v2.0/token";
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = _options.ClientId,
            ["client_secret"] = _options.ClientSecret,
            ["scope"] = _options.Scope
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, tokenUrl) { Content = content };
        using var response = await BillingHttpTransport.SendTokenAsync(httpClient, request,
            _options.MaximumResponseBytes, NormalizeTimeout(_options.RequestTimeout), cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            if (diagnostic)
                throw new HttpRequestException("Dependency authentication failed.", null, response.StatusCode);
            await ThrowBillingTokenFailureAsync(response, cancellationToken);
        }
        return await ReadAsync<TokenResponse>(response, cancellationToken);
    }

    private async Task ThrowBillingTokenFailureAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var rawBody = response.Content is null
            ? null
            : await response.Content.ReadAsStringAsync(cancellationToken);
        var problem = TryReadProblem(rawBody);

        logger.LogError(
            "Billing service token acquisition failed. StatusCode={StatusCode}; TraceId={TraceId}; Code={Code}",
            (int)response.StatusCode,
            problem?.TraceId,
            problem?.Code);

        throw new BillingGatewayException(
            response.StatusCode == HttpStatusCode.TooManyRequests ? HttpStatusCode.TooManyRequests : HttpStatusCode.ServiceUnavailable,
            "Billing is temporarily unavailable.",
            "Kanban Tasker could not authenticate with the Billing service. Try again shortly.",
            problem?.TraceId,
            null,
            "billing_service_auth_unavailable",
            GetRetryAfter(response));
    }

    private void EnsureLocalBillingConfiguration()
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(_options.ClientId)) missing.Add("Billing:ClientId");
        if (string.IsNullOrWhiteSpace(_options.ClientSecret)) missing.Add("Billing:ClientSecret");
        if (string.IsNullOrWhiteSpace(_options.TokenUrl) && string.IsNullOrWhiteSpace(_options.BaseUrl)) missing.Add("Billing:BaseUrl");

        if (missing.Count > 0)
        {
            throw MissingConfiguration(missing);
        }
    }

    private void EnsureEntraBillingConfiguration()
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(_options.ClientId)) missing.Add("Billing:ClientId");
        if (string.IsNullOrWhiteSpace(_options.ClientSecret)) missing.Add("Billing:ClientSecret");
        if (string.IsNullOrWhiteSpace(_options.EntraTenantId)) missing.Add("Billing:EntraTenantId");
        if (string.IsNullOrWhiteSpace(_options.Scope)) missing.Add("Billing:Scope");

        if (missing.Count > 0)
        {
            throw MissingConfiguration(missing);
        }
    }

    private BillingGatewayException MissingConfiguration(IReadOnlyCollection<string> missing)
        => new(
            System.Net.HttpStatusCode.ServiceUnavailable,
            "Billing configuration is incomplete.",
            $"Billing is enabled, but required configuration is missing: {string.Join(", ", missing)}.",
            null,
            null,
            "billing_configuration_missing");

    private async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        using (response)
        {
            var payload = await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken)
                ?? throw new InvalidOperationException("Billing API returned an empty response.");
            if (_options is { Catalog: null, ProductCode: { } expected })
            {
                var actual = payload switch
                {
                    PlansResponse plans => plans.ProductCode,
                    BillingStatus status => status.ProductCode,
                    BillingEntitlements access => access.ProductCode,
                    BillingUsageSummary usage => usage.ProductCode,
                    BillingUsageQuoteResponse quote => quote.ProductCode,
                    BillingUsageReserveResponse reservation => reservation.ProductCode,
                    BillingLifecycleSyncResponse lifecycle => lifecycle.Status?.ProductCode,
                    BillingAccountDeletionResultDto deletion => deletion.ProductCode,
                    BillingCheckoutFinalizeResponse { CreditGrant: { } grant } => grant.ProductCode,
                    AppleTransactionVerifyResponse apple => apple.CreditGrant is { } a && a.ProductCode != expected
                        ? a.ProductCode : apple.ProductCode,
                    GooglePlayPurchaseVerifyResponse google => google.CreditGrant is { } g && g.ProductCode != expected
                        ? g.ProductCode : google.ProductCode,
                    _ => expected
                };
                if (!string.Equals(actual, expected, StringComparison.Ordinal))
                    throw new BillingGatewayException(HttpStatusCode.ServiceUnavailable, "Billing unavailable",
                        "The service identity does not match the configured Billing product.", null, null, "billing_product_mismatch");
            }
            return payload;
        }
    }

    private BillingPlan NormalizePlan(PlanResponse plan)
    {
        // An independent catalog must positively identify a supported checkout.
        // Managed deployments keep their existing catalog and legacy availability default.
        var available = _options.Catalog is not null
            ? plan.CheckoutAvailable ?? true
            : _options.ProductCode is not null && plan.CheckoutAvailable == true &&
                plan.CheckoutProvider == "stripe" && plan.UnitAmount > 0 &&
                string.Equals(plan.Currency, "usd", StringComparison.OrdinalIgnoreCase);
        var result = new BillingPlan(plan.PlanCode, plan.DisplayName, plan.Description, plan.BillingInterval,
            plan.Currency, plan.UnitAmount, plan.Features, plan.Entitlements, available, plan.CheckoutUnavailableReason);
        return result with { Features = result.EffectiveFeatures };
    }

    internal static BillingEntitlements NormalizeEntitlements(BillingEntitlements entitlements, CatalogPolicy? policy)
    {
        if (policy == null) return entitlements;
        if (KanbanBillingCatalogValidator.IsActivePersonalIncomplete(entitlements, policy))
        {
            throw new BillingGatewayException(
                HttpStatusCode.ServiceUnavailable,
                "Billing access is temporarily unavailable",
                KanbanBillingCatalogValidator.IncompleteMessage,
                null,
                null,
                KanbanBillingCatalogValidator.IncompleteCode);
        }

        if (!string.Equals(entitlements.PlanCode, "free", StringComparison.OrdinalIgnoreCase))
        {
            return entitlements;
        }

        var features = new Dictionary<string, object?>(entitlements.Features, StringComparer.OrdinalIgnoreCase);
        // Older Free catalogs omitted this feature. Never overwrite an explicit denial.
        features.TryAdd(WorkspaceAccessFeature, true);
        features.TryAdd(AiAssistantFeature, false);
        if (!features.TryGetValue("attachments.enabled", out var attachmentAccess) || attachmentAccess is null or JsonElement { ValueKind: JsonValueKind.Null })
            features["attachments.enabled"] = false;
        SetDefaultNumericFeature(features, MaxWorkspacesFeature, policy.FreeWorkspaces);
        SetDefaultNumericFeature(features, MaxBoardsFeature, policy.FreeBoards);
        SetDefaultNumericFeature(features, MaxTasksFeature, policy.FreeTasks, long.MaxValue);
        SetDefaultNumericFeature(features, MaxListsFeature, policy.FreeLists);
        SetDefaultNumericFeature(features, MaxListItemsFeature, policy.FreeListItems, long.MaxValue);

        return entitlements with { Features = features };
    }

    private static void SetDefaultNumericFeature(
        IDictionary<string, object?> features,
        string key,
        int fallback,
        long maximum = int.MaxValue)
    {
        if (!features.TryGetValue(key, out var value) || value is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            features[key] = fallback;
            return;
        }

        long? number = value switch
        {
            int integer => integer,
            long integer => integer,
            JsonElement { ValueKind: JsonValueKind.Number } element when element.TryGetInt64(out var integer) => integer,
            _ => null
        };
        if (number is null or < 0 || number > maximum)
            throw new BillingGatewayException(HttpStatusCode.ServiceUnavailable,
                "Billing access is temporarily unavailable", "Cloud access limits could not be verified. Try again shortly.",
                null, null, KanbanBillingCatalogValidator.IncompleteCode);
    }

    private sealed record PlansResponse(string ProductCode, IReadOnlyList<PlanResponse> Plans);

    private sealed record PlanResponse(
        string PlanCode, string DisplayName, string? Description, string BillingInterval,
        string? Currency, int? UnitAmount, IReadOnlyDictionary<string, object?>? Features,
        IReadOnlyDictionary<string, object?>? Entitlements, bool? CheckoutAvailable,
        string? CheckoutUnavailableReason, string? CheckoutProvider);

    private sealed record BillingProblemDetails(string? Title, string? Detail, int? Status, string? TraceId, string? Code);

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("token_type")] string TokenType,
        [property: JsonPropertyName("expires_in")] int? ExpiresIn,
        string Scope);
}
