using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.Presentation.Services;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed class ModeAwareWorkspaceTagCatalogService(
    LocalWorkspaceTagCatalogService local,
    RemoteWorkspaceTagCatalogService cloud,
    IWorkspaceDataModeService dataMode) : IWorkspaceTagCatalogService, IClientTagCatalogSessionFactory
{
    public Task<IClientTagCatalogSession?> OpenTagSessionAsync(int workspaceId, CancellationToken cancellationToken = default) =>
        dataMode.IsCloudMode ? cloud.OpenTagSessionAsync(workspaceId, cancellationToken) : Task.FromResult<IClientTagCatalogSession?>(null);

    internal (System.Func<int, CancellationToken, Task> Delete, System.IDisposable? Owner) CapturePickerDeletion(int workspaceId)
    {
        if (dataMode.IsCloudMode)
        {
            var owner = cloud.CaptureSession(workspaceId);
            return (owner.DeleteAsync, owner);
        }

        return ((id, token) => dataMode.IsCloudMode
            ? throw new System.OperationCanceledException("The workspace mode changed.")
            : local.DeleteTagAsync(workspaceId, id, token), null);
    }

    private IWorkspaceTagCatalogService Current => dataMode.IsCloudMode ? cloud : local;

    public Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(int workspaceId, CancellationToken cancellationToken = default) =>
        Current.GetTagsAsync(workspaceId, cancellationToken);

    public Task<TaskTagDto> SaveTagAsync(int workspaceId, TaskTagDto tag, CancellationToken cancellationToken = default) =>
        Current.SaveTagAsync(workspaceId, tag, cancellationToken);

    public Task DeleteTagAsync(int workspaceId, int tagId, CancellationToken cancellationToken = default) =>
        Current.DeleteTagAsync(workspaceId, tagId, cancellationToken);
}
