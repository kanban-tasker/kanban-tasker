using System;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.Shared.Services;

public interface IProtocolActivationRouter
{
    void QueueActivationUri(Uri uri);

    Task ProcessPendingAsync(CancellationToken cancellationToken = default);

    Task ProcessAppActivatedAsync(CancellationToken cancellationToken = default);
}
