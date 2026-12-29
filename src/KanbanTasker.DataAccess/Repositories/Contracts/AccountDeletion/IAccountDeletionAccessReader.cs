namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IAccountDeletionAccessReader
{
    Task<bool> IsPendingAsync(int? authenticatedProfileId, string provider, string subject, CancellationToken cancellationToken);
}
