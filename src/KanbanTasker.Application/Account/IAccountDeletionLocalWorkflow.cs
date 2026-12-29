using KanbanTasker.Application.Billing;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Account;

public interface IAccountDeletionLocalWorkflow
{
    Task CompleteOwnedAsync(AccountDeletionLocalRequest request, BillingAccountDeletionResultDto billingResult,
        CancellationToken cancellationToken);
}

public sealed record AccountDeletionLocalRequest(
    long OperationId, int AccountId, string AttemptToken, string RecipientEmail, string DisplayName,
    BillingStatus? BillingStatus);

public sealed class AccountDeletionPendingException : KanbanTasker.DataAccess.Repositories.Contracts.AccountDeletionAdmissionException;

public sealed class AccountDeletionOwnershipLostException() : InvalidOperationException(
    "This attempt no longer owns account deletion.");
