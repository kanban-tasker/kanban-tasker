using KanbanTasker.DataAccess.Entities;

namespace KanbanTasker.Api.Email;

public interface ITransactionalEmailProviderSender
{
    string Provider { get; }

    Task SendAsync(
        TransactionalEmailOutboxMessageEntity message,
        CancellationToken cancellationToken = default);
}
