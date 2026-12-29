using KanbanTasker.DataAccess.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.Workspaces;

public sealed class LocalWorkspaceSelectionDataSource(EfWorkspaceServices workspaceServices) : IWorkspaceSelectionDataSource
{
    public Task<WorkspaceCatalogLoadResult> LoadWorkspacesAsync(bool includeArchived, CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(WorkspaceCatalogLoadResult.Available(workspaceServices.GetWorkspaces(includeArchived)));
    }

    public Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<WorkspaceDto>>(workspaceServices.GetWorkspaces());
    }

    public Task<WorkspaceDto?> SaveWorkspaceAsync(WorkspaceDto workspace, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = workspaceServices.SaveWorkspace(workspace);
        return Task.FromResult(result.Success ? result.Entity : null);
    }
}
