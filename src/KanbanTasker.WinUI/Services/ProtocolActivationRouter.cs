using KanbanTasker.Shared.Services;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services;

public sealed class ProtocolActivationRouter(
    IBillingCheckoutReturnCoordinator billingCoordinator,
    IExternalAuthReturnCoordinator externalAuthCoordinator,
    IMicrosoftTodoReturnCoordinator microsoftTodoCoordinator,
    IWorkspaceDataModeService dataModeService) : IProtocolActivationRouter
{
    public void QueueActivationUri(Uri uri)
    {
        if (dataModeService.IsLocalOnly) return;
        billingCoordinator.QueueActivationUri(uri);
        externalAuthCoordinator.QueueActivationUri(uri);
        microsoftTodoCoordinator.QueueActivationUri(uri);
    }

    public async Task ProcessPendingAsync(CancellationToken cancellationToken = default)
    {
        if (dataModeService.IsLocalOnly) return;
        await billingCoordinator.ProcessPendingAsync(cancellationToken);
        await externalAuthCoordinator.ProcessPendingAsync(cancellationToken);
        await microsoftTodoCoordinator.ProcessPendingAsync(cancellationToken);
    }

    public Task ProcessAppActivatedAsync(CancellationToken cancellationToken = default) =>
        dataModeService.IsLocalOnly ? Task.CompletedTask : billingCoordinator.ProcessAppActivatedAsync(cancellationToken);
}
