using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Shared.Services;

public interface IWorkspaceSelectionService : IWorkspaceContext
{
    event EventHandler? SelectedWorkspaceChanged;

    ObservableCollection<WorkspaceDto> Workspaces { get; }
    WorkspaceDto? SelectedWorkspace { get; }
    bool IsLoaded { get; }
    bool IsBusy { get; }
    bool IsSignInRequired { get; }
    bool IsAccessEnded { get; }
    bool IsEnvironmentAccessDenied => false;
    string StatusText { get; }
    string? LastOperationErrorCode { get; }

    Task InitializeAsync(bool force = false);
    async Task<WorkspaceCatalogLoadResult> LoadWorkspaceCatalogAsync(bool includeArchived, CancellationToken cancellationToken = default) =>
        WorkspaceCatalogLoadResult.Available(await GetWorkspacesAsync(includeArchived));
    Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(bool includeArchived);
    void ClearSessionState() { }
    Task SelectWorkspaceAsync(WorkspaceDto? workspace);
    Task<WorkspaceDto?> CreateWorkspaceAsync(string name, string? description);
    Task<WorkspaceDto?> UpdateWorkspaceAsync(int workspaceId, string name, string? description);
    Task<bool> ArchiveWorkspaceAsync(int workspaceId);
    Task<WorkspaceDto?> RestoreWorkspaceAsync(int workspaceId);
    Task<WorkspaceDeletionImpactDto?> GetWorkspaceDeletionImpactAsync(int workspaceId) =>
        Task.FromResult<WorkspaceDeletionImpactDto?>(null);
    Task<bool> DeleteWorkspacePermanentlyAsync(int workspaceId) => Task.FromResult(false);
    Task<WorkspaceDto?> RenameSelectedWorkspaceAsync(string name, string? description);
    Task<bool> ArchiveSelectedWorkspaceAsync();
}
