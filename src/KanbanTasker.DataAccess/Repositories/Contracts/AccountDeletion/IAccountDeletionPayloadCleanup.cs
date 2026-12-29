namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IAccountDeletionPayloadCleanup
{
    Task<int> ClearExpiredAsync(int limit, CancellationToken cancellationToken);
}
