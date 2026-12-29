namespace KanbanTasker.DataAccess.Repositories.Contracts;

public sealed record PendingBillingMutation(Guid Id, string Kind, int ReceiptProtocolVersion);
public interface IBillingMutationRecoveryRepository
{
    Task<IReadOnlyList<PendingBillingMutation>> ReadPendingAsync(int accountId, CancellationToken cancellationToken);
}
