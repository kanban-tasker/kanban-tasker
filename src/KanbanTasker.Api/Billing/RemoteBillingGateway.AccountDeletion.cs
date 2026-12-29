using System.Globalization;
using KanbanTasker.Application.Account;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Billing;

public sealed partial class RemoteBillingGateway : IAccountDeletionBillingGateway
{
    public async Task<AccountDeletionBillingOperation> BeginDeletionAsync(int accountId, string requestedOperationId,
        CancellationToken cancellationToken)
    {
        RequireDeletionEnabled();
        var path = DeletionPath(accountId, requestedOperationId);
        var response = await SendMutationAsync<DeletionOperationResponse>(accountId.ToString(CultureInfo.InvariantCulture),
            BillingCacheMutationKind.Deletion, HttpMethod.Post, path, new { accountType = "user" }, cancellationToken);
        return MapDeletion(accountId, response);
    }

    public async Task<AccountDeletionBillingOperation> ReadDeletionAsync(int accountId, string operationId,
        bool includeResultDetails, CancellationToken cancellationToken)
    {
        RequireDeletionEnabled();
        var path = DeletionPath(accountId, operationId) + (includeResultDetails ? "?includeResultDetails=true" : string.Empty);
        using var response = await SendAsync(HttpMethod.Get, path, null, cancellationToken);
        var result = MapDeletion(accountId, await ReadAsync<DeletionOperationResponse>(response, cancellationToken));
        if (result.OperationId != operationId) throw new InvalidDataException("Billing deletion identity changed.");
        return result;
    }

    public async Task<AccountDeletionBillingOperation> ConfirmDeletionAsync(int accountId, string operationId,
        CancellationToken cancellationToken)
    {
        RequireDeletionEnabled();
        // The local profile and its caches are already gone. Confirmation uses the
        // persisted canonical identity, not a new account mutation/cache generation.
        using var response = await SendAsync(HttpMethod.Post, DeletionPath(accountId, operationId) + "/confirm",
            new { }, cancellationToken);
        var result = MapDeletion(accountId, await ReadAsync<DeletionOperationResponse>(response, cancellationToken));
        if (result.OperationId != operationId) throw new InvalidDataException("Billing deletion identity changed.");
        return result;
    }

    private void RequireDeletionEnabled()
    {
        if (!IsEnabled) throw new InvalidOperationException("Accepted Billing deletion cannot continue while Billing is disabled.");
    }

    private static string DeletionPath(int accountId, string operationId)
    {
        if (accountId < 1 || !ValidDeletionIdentity(operationId))
            throw new ArgumentException("A valid account and canonical deletion operation are required.");
        return $"/internal/accounts/{accountId.ToString(CultureInfo.InvariantCulture)}/deletions/{Uri.EscapeDataString(operationId)}";
    }

    private static bool ValidDeletionIdentity(string? value) => value is { Length: > 0 and <= 64 }
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or ':' or '-');

    private static AccountDeletionBillingOperation MapDeletion(int accountId, DeletionOperationResponse response)
    {
        if (!ValidDeletionIdentity(response.OperationId)) throw new InvalidDataException("Billing deletion identity is invalid.");
        var status = response.Status switch
        {
            "pending" or "processing" => AccountDeletionBillingStatus.Pending,
            "attention" => AccountDeletionBillingStatus.Attention,
            "ready_for_product_confirmation" => AccountDeletionBillingStatus.ReadyForProductConfirmation,
            "completed" => AccountDeletionBillingStatus.Completed,
            _ => throw new InvalidDataException("Billing deletion state is unsupported.")
        };
        if (response.ResultDetails is { } result && (result.AccountId != accountId.ToString(CultureInfo.InvariantCulture)
            || !result.Deleted || status is AccountDeletionBillingStatus.Pending or AccountDeletionBillingStatus.Attention))
            throw new InvalidDataException("Billing deletion result ownership or completion is inconsistent.");
        return new(response.OperationId, status, response.ResultDetails);
    }

    private sealed record DeletionOperationResponse(string OperationId, string Status,
        BillingAccountDeletionResultDto? ResultDetails = null);
}
