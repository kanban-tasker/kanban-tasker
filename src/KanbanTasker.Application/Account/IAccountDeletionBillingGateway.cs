using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Account;

public interface IAccountDeletionBillingGateway
{
    bool IsEnabled { get; }
    Task<AccountDeletionBillingOperation> BeginDeletionAsync(int accountId, string requestedOperationId, CancellationToken cancellationToken);
    Task<AccountDeletionBillingOperation> ReadDeletionAsync(int accountId, string operationId, bool includeResultDetails, CancellationToken cancellationToken);
    Task<AccountDeletionBillingOperation> ConfirmDeletionAsync(int accountId, string operationId, CancellationToken cancellationToken);
}

public enum AccountDeletionBillingStatus
{
    Pending,
    Attention,
    ReadyForProductConfirmation,
    Completed
}

public sealed record AccountDeletionBillingOperation(
    string OperationId, AccountDeletionBillingStatus Status, BillingAccountDeletionResultDto? ResultDetails);
