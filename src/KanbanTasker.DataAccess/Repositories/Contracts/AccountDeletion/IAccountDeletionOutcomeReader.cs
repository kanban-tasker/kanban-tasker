namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IAccountDeletionOutcomeReader
{
    Task<IReadOnlyList<string>> ReadWarningCodesAsync(int accountId, CancellationToken cancellationToken);
}
