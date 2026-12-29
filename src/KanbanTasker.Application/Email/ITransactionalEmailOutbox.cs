using KanbanTasker.DataAccess;

namespace KanbanTasker.Application.Email;

public interface ITransactionalEmailOutbox
{
    Task EnqueueAsync(
        TransactionalEmailRequest request,
        CancellationToken cancellationToken = default);

    Task EnqueueOnceAsync(
        TransactionalEmailRequest request,
        CancellationToken cancellationToken = default);

    Task<bool> AddOnceAsync(
        KanbanDbContext db,
        TransactionalEmailRequest request,
        CancellationToken cancellationToken = default);
}
