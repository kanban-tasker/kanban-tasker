using KanbanTasker.DataAccess.Entities;

namespace KanbanTasker.Api.Email;

public interface ITransactionalEmailSender
{
    Task SendAsync(
        TransactionalEmailOutboxMessageEntity message,
        CancellationToken cancellationToken = default);
}
