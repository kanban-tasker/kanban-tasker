using System.Globalization;
using System.Text.Json;
using KanbanTasker.Application.Billing;

namespace KanbanTasker.Api.Billing;

public sealed partial class RemoteBillingGateway : IBillingMutationRecoveryGateway
{
    public async Task<BillingMutationOutcome> ReconcileAsync(int accountId, Guid identity, string kind, CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<KanbanTasker.DataAccess.Repositories.Contracts.BillingCacheMutationKind>(kind, out var parsed)
            || !Enum.IsDefined(parsed) || parsed == KanbanTasker.DataAccess.Repositories.Contracts.BillingCacheMutationKind.Deletion)
            throw new InvalidDataException("Unsupported mutation receipt kind.");
        var account = accountId.ToString(CultureInfo.InvariantCulture);
        using var response = await SendAsync(HttpMethod.Post, $"/internal/accounts/{account}/mutations/{identity:D}/{kind}/reconcile", new { }, cancellationToken);
        var receipt = await ReadAsync<MutationReceipt>(response, cancellationToken);
        if (receipt.OperationId != identity || receipt.AccountId != account || receipt.Kind != kind)
            throw new InvalidDataException("Mutation receipt identity does not match.");
        return receipt.State switch
        {
            "succeeded" => BillingMutationOutcome.Succeeded,
            "rejected" => BillingMutationOutcome.Rejected,
            "not_admitted" => BillingMutationOutcome.NotAdmitted,
            "executing" => BillingMutationOutcome.Executing,
            "uncertain" => BillingMutationOutcome.Uncertain,
            _ => throw new InvalidDataException("Unknown mutation receipt state.")
        };
    }
    private sealed record MutationReceipt(Guid OperationId, string AccountId, string Kind, string State);
}
