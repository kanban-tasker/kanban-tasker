using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.Workspaces;

public sealed class ModeAwareWorkspaceSelectionDataSource(
    LocalWorkspaceSelectionDataSource local,
    RemoteWorkspaceSelectionDataSource cloud,
    IWorkspaceDataModeService dataMode) : IWorkspaceSelectionDataSource
{
    private IWorkspaceSelectionDataSource Current => dataMode.IsCloudMode ? cloud : local;
    public IWorkspaceSelectionDataSource Capture() => Current;

    public Task<WorkspaceCatalogLoadResult> LoadWorkspacesAsync(bool includeArchived, CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null) =>
        Current.LoadWorkspacesAsync(includeArchived, cancellationToken, account);

    public Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(CancellationToken cancellationToken = default) =>
        Current.GetWorkspacesAsync(cancellationToken);

    public Task<WorkspaceDto?> SaveWorkspaceAsync(WorkspaceDto workspace, CancellationToken cancellationToken = default) =>
        Current.SaveWorkspaceAsync(workspace, cancellationToken);
}
