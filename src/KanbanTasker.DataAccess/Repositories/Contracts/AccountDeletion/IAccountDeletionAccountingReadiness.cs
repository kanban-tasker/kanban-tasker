namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IAccountDeletionAccountingReadiness
{
    Task<bool> IsReadyAsync(int accountId, CancellationToken cancellationToken);
}
