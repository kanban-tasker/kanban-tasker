using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.Workspaces;

public interface IWorkspaceSelectionDataSource
{
    IWorkspaceSelectionDataSource Capture() => this;
    Task<WorkspaceCatalogLoadResult> LoadWorkspacesAsync(bool includeArchived, CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null);

    Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(CancellationToken cancellationToken = default);

    Task<WorkspaceDto?> SaveWorkspaceAsync(WorkspaceDto workspace, CancellationToken cancellationToken = default);
}

public interface IWorkspaceInitialPageReader
{
    Task<WorkspaceCatalogLoadResult> LoadInitialWorkspacesAsync(
        CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null);
}

public interface IWorkspaceOperationSource
{
    Task<IWorkspaceServices> CaptureOperationsAsync(CancellationToken cancellationToken = default);
}
