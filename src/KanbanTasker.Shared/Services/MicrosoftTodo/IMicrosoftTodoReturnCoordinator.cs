using System;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.Shared.Services;

public interface IMicrosoftTodoReturnCoordinator
{
    void QueueActivationUri(Uri uri);

    Task ProcessPendingAsync(CancellationToken cancellationToken = default);

    string? ConsumeStatusMessage();
}
