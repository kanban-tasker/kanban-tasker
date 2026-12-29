using System.Net;
using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<bool> SupportsDurableAccountDeletionAsync(CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Get, "api/v1/account/deletion/capabilities",
            null, accountAccessToken, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return false;
        await EnsureSuccessAsync(response, cancellationToken);
        var capability = await response.Content.ReadFromJsonAsync<DeletionCapabilities>(JsonOptions, cancellationToken);
        if (capability is not { Version: 1, DurableDeletion: true })
            throw new InvalidDataException("The account deletion recovery contract is not supported.");
        return true;
    }

    public async Task<AccountDeletionOperationDto?> GetCurrentAccountDeletionAsync(CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Get, "api/v1/account/deletion/operations/current",
            null, accountAccessToken, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            var failure = await KanbanApiException.FromResponseAsync(response, cancellationToken);
            if (failure.Code == "account_deletion_operation_not_found") return null;
            throw failure;
        }
        return await ReadDeletionOperationAsync(response, cancellationToken);
    }

    public async Task<AccountDeletionOperationDto> BeginAccountDeletionAsync(AccountDeletionRequestDto request,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post, "api/v1/account/deletion/operations",
            JsonContent.Create(request), accountAccessToken, cancellationToken);
        return await ReadDeletionOperationAsync(response, cancellationToken);
    }

    public async Task<AccountDeletionOperationDto> GetAccountDeletionStatusAsync(string statusReceipt,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(statusReceipt);
        // This readonly receipt remains usable after deletion removes the account session.
        using var response = await SendAccountRequestAsync(HttpMethod.Post, "api/v1/account/deletion/operations/status",
            JsonContent.Create(new AccountDeletionStatusRequestDto(statusReceipt)), string.Empty, cancellationToken);
        return await ReadDeletionOperationAsync(response, cancellationToken);
    }

    public async Task<AccountDeletionOperationDto> AcknowledgeAccountDeletionAsync(string statusReceipt,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(statusReceipt);
        using var response = await SendAccountRequestAsync(HttpMethod.Post, "api/v1/account/deletion/operations/acknowledge",
            JsonContent.Create(new AccountDeletionStatusRequestDto(statusReceipt)), accountAccessToken, cancellationToken);
        return await ReadDeletionOperationAsync(response, cancellationToken);
    }

    public async Task<AccountDeletionOperationDto> ReauthorizeAccountDeletionAsync(AccountDeletionResumeRequestDto request,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post, "api/v1/account/deletion/operations/reauthorize",
            JsonContent.Create(request), accountAccessToken, cancellationToken);
        return await ReadDeletionOperationAsync(response, cancellationToken);
    }

    private async Task<AccountDeletionOperationDto> ReadDeletionOperationAsync(HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        await EnsureSuccessAsync(response, cancellationToken);
        var operation = await response.Content.ReadFromJsonAsync<AccountDeletionOperationDto>(JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The account deletion response is empty.");
        if (operation.State is not ("pending" or "reauthorization_required" or "reconciliation_required" or "completed")
            || operation.Deleted != (operation.State == "completed") || operation.RetryAfterSeconds < 0
            || string.IsNullOrWhiteSpace(operation.OperationId))
            throw new InvalidDataException("The account deletion response is invalid.");
        return operation;
    }

    private sealed record DeletionCapabilities(int Version, bool DurableDeletion);
}
