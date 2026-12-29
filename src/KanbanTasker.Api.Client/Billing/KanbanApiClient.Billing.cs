using System.Net;
using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<IReadOnlyList<BillingPlanDto>> GetBillingPlansAsync(CancellationToken cancellationToken = default) =>
        await GetJsonAsync<IReadOnlyList<BillingPlanDto>>(
            "api/v1/billing/plans",
            cancellationToken,
            suppressUnavailableException: true,
            returnDefaultOnServiceUnavailable: true) ?? [];

    public async Task<BillingStatusDto?> GetBillingStatusAsync(
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        await GetJsonAsync<BillingStatusDto>(
            refresh ? "api/v1/billing/status?refresh=true" : "api/v1/billing/status",
            cancellationToken,
            suppressUnavailableException: true,
            returnDefaultOnServiceUnavailable: true);

    public async Task<BillingEntitlementsDto?> GetBillingEntitlementsAsync(
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        await GetJsonAsync<BillingEntitlementsDto>(
            refresh ? "api/v1/billing/entitlements?refresh=true" : "api/v1/billing/entitlements",
            cancellationToken,
            suppressUnavailableException: true,
            returnDefaultOnServiceUnavailable: true);

    public async Task<BillingUsageSummaryDto?> GetBillingUsageSummaryAsync(
        string? meterCode = null,
        CancellationToken cancellationToken = default)
    {
        var path = string.IsNullOrWhiteSpace(meterCode)
            ? "api/v1/billing/usage-summary"
            : $"api/v1/billing/usage-summary?meterCode={Uri.EscapeDataString(meterCode)}";
        return await GetJsonAsync<BillingUsageSummaryDto>(
            path,
            cancellationToken,
            suppressUnavailableException: true,
            returnDefaultOnServiceUnavailable: true);
    }

    public async Task<BillingOverviewDto?> GetBillingOverviewAsync(
        bool refresh = false,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null) =>
        await GetJsonAsync<BillingOverviewDto>(
            OverviewPath(refresh),
            cancellationToken,
            suppressUnavailableException: true,
            returnDefaultOnServiceUnavailable: true,
            accountAccessToken: accountAccessToken);

    private static string OverviewPath(bool refresh) =>
        refresh ? "api/v1/billing/overview?refresh=true" : "api/v1/billing/overview";

    // Retry only a discarded read, with the original identity and a fresh ownership check.
    public async Task<BillingOverviewDto?> GetBillingOverviewForAccountAsync(
        bool refresh, string accountAccessToken, Action ensureCurrentAccount, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountAccessToken);
        ArgumentNullException.ThrowIfNull(ensureCurrentAccount);

        try
        {
            return await GetJsonAsync<BillingOverviewDto>(OverviewPath(refresh), cancellationToken,
                suppressUnavailableException: true, accountAccessToken: accountAccessToken);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            if (ex.Code != "billing_access_refresh_required" || ex.RetryAfter is not { } delay
                || delay < TimeSpan.Zero || delay > TimeSpan.FromSeconds(5))
                return null;

            await Task.Delay(delay, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            ensureCurrentAccount();
            return await GetBillingOverviewAsync(refresh, cancellationToken, accountAccessToken);
        }
    }

    public async Task<AttachmentStorageUsageDto?> GetBillingStorageUsageAsync(CancellationToken cancellationToken = default) =>
        await GetJsonAsync<AttachmentStorageUsageDto>(
            "api/v1/billing/storage-usage",
            cancellationToken,
            suppressUnavailableException: true,
            returnDefaultOnServiceUnavailable: true);

    public async Task<BillingCheckoutResponseDto> CreateBillingCheckoutAsync(
        BillingCheckoutRequestDto request,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        using var message = CreateBillingRequest("api/v1/billing/checkout", accountAccessToken);
        message.Content = JsonContent.Create(request);
        using var response = await httpClient.SendAsync(message, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<BillingCheckoutResponseDto>(cancellationToken))!;
    }

    public async Task<BillingCheckoutFinalizeResponseDto> FinalizeBillingCheckoutAsync(
        BillingCheckoutFinalizeRequestDto request,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        using var message = CreateBillingRequest("api/v1/billing/checkout/finalize", accountAccessToken);
        message.Content = JsonContent.Create(request);
        using var response = await httpClient.SendAsync(message, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<BillingCheckoutFinalizeResponseDto>(cancellationToken))!;
    }

    public async Task<BillingPortalResponseDto> CreateBillingPortalAsync(
        BillingPortalRequestDto request,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        using var message = CreateBillingRequest("api/v1/billing/portal", accountAccessToken);
        message.Content = JsonContent.Create(request);
        using var response = await httpClient.SendAsync(message, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<BillingPortalResponseDto>(cancellationToken))!;
    }

    private static HttpRequestMessage CreateBillingRequest(string path, string? accountAccessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (accountAccessToken is not null) request.Options.Set(ApiRequestOptions.PinnedAccessToken, accountAccessToken);
        return request;
    }

    public async Task<BillingLifecycleSyncResponseDto?> SyncBillingLifecycleAsync(CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var request = CreateBillingRequest("api/v1/billing/lifecycle/sync", accountAccessToken);
        request.Options.Set(ApiRequestOptions.SuppressUnavailableException, true);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            return null;
        }

        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<BillingLifecycleSyncResponseDto>(cancellationToken))!;
    }

    public async Task<AppleTransactionVerifyResponseDto> VerifyAppleTransactionAsync(
        AppleTransactionVerifyRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("api/v1/billing/apple/transactions/verify", request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<AppleTransactionVerifyResponseDto>(cancellationToken))!;
    }

    public async Task<ApplePurchaseContextDto> GetApplePurchaseContextAsync(
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/billing/apple/purchase-context");
        using var response = await httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ApplePurchaseContextDto>(cancellationToken))!;
    }

    public async Task<GooglePlayCatalogDto?> GetGooglePlayCatalogAsync(
        CancellationToken cancellationToken = default) =>
        await GetJsonAsync<GooglePlayCatalogDto>(
            "api/v1/billing/google-play/catalog",
            cancellationToken);

    public async Task<GooglePlayPurchaseContextDto> GetGooglePlayPurchaseContextAsync(
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/billing/google-play/purchase-context");
        using var response = await httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<GooglePlayPurchaseContextDto>(cancellationToken))!;
    }

    public async Task<GooglePlayPurchaseVerifyResponseDto> VerifyGooglePlayPurchaseAsync(
        GooglePlayPurchaseVerifyRequestDto request,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(
            "api/v1/billing/google-play/purchases/verify",
            request,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<GooglePlayPurchaseVerifyResponseDto>(cancellationToken))!;
    }
}
