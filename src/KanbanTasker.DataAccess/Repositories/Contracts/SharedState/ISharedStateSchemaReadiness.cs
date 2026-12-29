namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface ISharedStateSchemaReadiness
{
    Task<bool> IsReadyAsync(CancellationToken cancellationToken);
}
