using KanbanTasker.Shared.Services;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.DataAccess.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.WinUI.Services.Workspaces;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed class ModeAwareWorkspaceServices(
    EfWorkspaceServices local,
    RemoteWorkspaceServices cloud,
    IWorkspaceDataModeService dataMode,
    IBackendSessionService session,
    IApiAccessTokenProvider tokens) : IWorkspaceServices, IWorkspaceOperationSource
{
    private IWorkspaceServices Current => dataMode.IsCloudMode ? cloud : local;

    public async Task<IWorkspaceServices> CaptureOperationsAsync(CancellationToken cancellationToken = default)
    {
        var mode = dataMode.CurrentMode;
        if (mode == WorkspaceDataMode.Local) return local;
        var generation = session.AuthenticationGeneration;
        var id = session.GetRememberedUser()?.Id ?? throw new UnauthorizedAccessException("Sign in before changing cloud workspaces.");
        void Verify()
        {
            cancellationToken.ThrowIfCancellationRequested();
            session.CommitAccountState(id, generation, () =>
            {
                if (mode != dataMode.CurrentMode) throw new OperationCanceledException("Workspace data mode changed.");
            });
        }
        Verify();
        var token = await tokens.GetAccessTokenAsync(cancellationToken);
        Verify();
        if (string.IsNullOrWhiteSpace(token)) throw new UnauthorizedAccessException("Sign in before changing cloud workspaces.");
        return cloud.ForAccount(token);
    }

    public List<WorkspaceDto> GetWorkspaces() => Current.GetWorkspaces();

    public List<WorkspaceDto> GetWorkspaces(bool includeArchived) => Current.GetWorkspaces(includeArchived);

    public WorkspaceDto? GetWorkspace(int workspaceId) => Current.GetWorkspace(workspaceId);

    public RowOpResult<WorkspaceDto> SaveWorkspace(WorkspaceDto workspace) => Current.SaveWorkspace(workspace);

    public RowOpResult ArchiveWorkspace(int workspaceId) => Current.ArchiveWorkspace(workspaceId);

    public RowOpResult<WorkspaceDto> RestoreWorkspace(int workspaceId) => Current.RestoreWorkspace(workspaceId);

    public RowOpResult<WorkspaceDeletionImpactDto> GetWorkspaceDeletionImpact(int workspaceId) =>
        Current.GetWorkspaceDeletionImpact(workspaceId);

    public RowOpResult DeleteWorkspacePermanently(int workspaceId) =>
        Current.DeleteWorkspacePermanently(workspaceId);
}
