using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<AuthUserDto?> GetCurrentUserAsync(CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<AuthUserDto>("api/v1/auth/me", cancellationToken, accountAccessToken: accountAccessToken);

    public async Task<AccountDeletionSummaryDto?> GetAccountDeletionSummaryAsync(CancellationToken cancellationToken = default) =>
        await GetJsonAsync<AccountDeletionSummaryDto>("api/v1/account/deletion", cancellationToken);

    public async Task<AccountDeletionResultDto> DeleteAccountAsync(
        AccountDeletionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("api/v1/account/deletion", request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<AccountDeletionResultDto>(cancellationToken))!;
    }

    public async Task<IReadOnlyList<UserIdentityDto>> GetIdentitiesAsync(CancellationToken cancellationToken = default) =>
        await GetJsonAsync<IReadOnlyList<UserIdentityDto>>("api/v1/auth/identities", cancellationToken) ?? [];

    public async Task<AuthSessionDto> ExchangeAppleCodeAsync(
        string code,
        string clientKind,
        string deviceName,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("api/v1/auth/session/exchange-code", new AuthCodeExchangeRequestDto
        {
            Code = code,
            ClientKind = clientKind,
            DeviceName = deviceName
        }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<AuthSessionDto>(cancellationToken))!;
    }

    public async Task<ProviderAuthorizeUrlDto> StartAppleLinkAsync(
        string returnUrl,
        string clientKind,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("api/v1/auth/identities/apple/link", new ProviderConnectRequestDto
        {
            ReturnUrl = returnUrl,
            ClientKind = clientKind
        }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ProviderAuthorizeUrlDto>(cancellationToken))!;
    }

    public async Task<ProviderAuthorizeUrlDto> StartAppleDeletionReauthorizationAsync(
        string returnUrl,
        string clientKind,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(
            "api/v1/auth/apple/deletion-reauthorization",
            new ProviderConnectRequestDto
            {
                ReturnUrl = returnUrl,
                ClientKind = clientKind
            },
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ProviderAuthorizeUrlDto>(cancellationToken))!;
    }

    public async Task<IdentityLinkResponseDto> LinkMicrosoftIdentityAsync(
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("api/v1/auth/identities/microsoft/link", new MicrosoftIdentityLinkRequestDto
        {
            AccessToken = accessToken
        }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<IdentityLinkResponseDto>(cancellationToken))!;
    }

    public async Task<IdentityReauthorizationGrantDto> ReauthorizeIdentityUnlinkWithMicrosoftAsync(
        int identityId,
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync(
            $"api/v1/auth/identities/{identityId}/unlink/reauthorization/microsoft",
            new IdentityReauthorizationRequestDto { AccessToken = accessToken },
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<IdentityReauthorizationGrantDto>(cancellationToken))!;
    }

    public async Task<ProviderAuthorizeUrlDto> StartAppleIdentityUnlinkReauthorizationAsync(
        int identityId,
        string returnUrl,
        string clientKind,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync(
            $"api/v1/auth/identities/{identityId}/unlink/reauthorization/apple",
            new ProviderConnectRequestDto { ReturnUrl = returnUrl, ClientKind = clientKind },
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ProviderAuthorizeUrlDto>(cancellationToken))!;
    }

    public async Task<AuthSessionDto> UnlinkIdentityAsync(
        int identityId,
        string reauthorizationGrant,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync(
            $"api/v1/auth/identities/{identityId}/unlink",
            new IdentityUnlinkRequestDto { ReauthorizationGrant = reauthorizationGrant },
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<AuthSessionDto>(cancellationToken))!;
    }

    public async Task<AuthUserDto> UpdateBillingContactAsync(string email, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PatchAsJsonAsync(
            "api/v1/auth/billing-contact",
            new BillingContactUpdateRequestDto { Email = email },
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<AuthUserDto>(cancellationToken))!;
    }
}
