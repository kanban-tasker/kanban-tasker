using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed class RemoteWorkspaceTagCatalogService(
    KanbanApiClient apiClient,
    IBackendSessionService? backendSession = null,
    IApiAccessTokenProvider? tokenProvider = null,
    IWorkspaceSelectionService? workspaceSelection = null,
    IWorkspaceDataModeService? dataMode = null) : IWorkspaceTagCatalogService, IClientTagCatalogSessionFactory
{
    public async Task<IClientTagCatalogSession?> OpenTagSessionAsync(int workspaceId, CancellationToken cancellationToken = default)
    {
        var owned = CaptureSession(workspaceId);
        try
        {
            if (await owned.SupportsPagingAsync(cancellationToken))
            {
                return owned;
            }

            owned.Dispose();
            return null;
        }
        catch { owned.Dispose(); throw; }
    }

    internal RemoteTagCatalogSession CaptureSession(int workspaceId)
    {
        if (backendSession is null || tokenProvider is null || workspaceSelection is null || dataMode is null)
        {
            throw new System.InvalidOperationException("Cloud tag ownership services are unavailable.");
        }

        return new RemoteTagCatalogSession(apiClient, backendSession, tokenProvider, workspaceSelection, dataMode, workspaceId);
    }

    public Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(int workspaceId, CancellationToken cancellationToken = default) =>
        apiClient.GetTagsAsync(workspaceId, cancellationToken);

    public Task<TaskTagDto> SaveTagAsync(int workspaceId, TaskTagDto tag, CancellationToken cancellationToken = default) =>
        apiClient.SaveTagAsync(workspaceId, tag, cancellationToken);

    public Task DeleteTagAsync(int workspaceId, int tagId, CancellationToken cancellationToken = default) =>
        apiClient.DeleteTagAsync(workspaceId, tagId, removeFromTasks: true, cancellationToken);
}
