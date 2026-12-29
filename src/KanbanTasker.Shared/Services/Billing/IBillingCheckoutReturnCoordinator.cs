using System;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.Shared.Services;

public interface IBillingCheckoutReturnCoordinator
{
    void QueueActivationUri(Uri uri);

    void MarkPortalOpened();

    Task ProcessPendingAsync(CancellationToken cancellationToken = default);

    Task ProcessAppActivatedAsync(CancellationToken cancellationToken = default);

    string? ConsumeStatusMessage();
}
