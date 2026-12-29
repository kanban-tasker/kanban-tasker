using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Application.Lists;

public sealed class ListItemConversionRetention(IListItemConversionReceiptRetention retention)
{
    public Task<int> PurgeExpiredAsync(CancellationToken cancellationToken) => retention.PurgeExpiredAsync(cancellationToken);
}
