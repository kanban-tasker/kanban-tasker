using KanbanTasker.DataAccess.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed class LocalWorkspaceTagCatalogService(EfTagServices tagServices) : IWorkspaceTagCatalogService
{
    public Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(int workspaceId, CancellationToken cancellationToken = default) =>
        Task.Run(() => tagServices.GetTags(workspaceId), cancellationToken);

    public async Task<TaskTagDto> SaveTagAsync(int workspaceId, TaskTagDto tag, CancellationToken cancellationToken = default)
    {
        var result = await Task.Run(() => tagServices.SaveTag(workspaceId, tag), cancellationToken);
        return result.Success
            ? result.Entity
            : throw new InvalidOperationException(result.ErrorMessage ?? "The tag could not be saved.");
    }

    public async Task DeleteTagAsync(int workspaceId, int tagId, CancellationToken cancellationToken = default)
    {
        var result = await Task.Run(() => tagServices.DeleteTag(workspaceId, tagId, removeFromTasks: true), cancellationToken);
        if (!result.Success)
        {
            throw new InvalidOperationException(result.ErrorMessage ?? "The tag could not be deleted.");
        }
    }
}
