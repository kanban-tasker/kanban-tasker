using KanbanTasker.Application.Billing;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Application.Account;

public enum AccountDeletionAccountingStatus { Ready, Pending, ReviewRequired }
public sealed class AccountDeletionAccountingRecovery(IBillingMutationRecoveryRepository mutations,
    IBillingCacheGenerationRepository generations, IBillingMutationRecoveryGateway gateway,
    IAccountDeletionAccountingReadiness readiness)
{
    public async Task<AccountDeletionAccountingStatus> CheckAsync(int accountId, CancellationToken cancellationToken)
    {
        var reviewRequired = false;
        foreach (var mutation in await mutations.ReadPendingAsync(accountId, cancellationToken))
        {
            if (mutation.ReceiptProtocolVersion != 1) { reviewRequired = true; continue; }
            var outcome = await gateway.ReconcileAsync(accountId, mutation.Id, mutation.Kind, cancellationToken);
            if (outcome is BillingMutationOutcome.Succeeded or BillingMutationOutcome.Rejected or BillingMutationOutcome.NotAdmitted)
                await generations.CompleteMutationAsync(accountId, mutation.Id, cancellationToken);
            else if (outcome == BillingMutationOutcome.Uncertain) reviewRequired = true;
        }
        if (reviewRequired) return AccountDeletionAccountingStatus.ReviewRequired;
        return await readiness.IsReadyAsync(accountId, cancellationToken)
            ? AccountDeletionAccountingStatus.Ready : AccountDeletionAccountingStatus.Pending;
    }
}
