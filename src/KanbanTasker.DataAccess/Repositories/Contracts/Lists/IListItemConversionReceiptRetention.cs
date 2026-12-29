namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IListItemConversionReceiptRetention
{
    Task<int> PurgeExpiredAsync(CancellationToken cancellationToken);
}
