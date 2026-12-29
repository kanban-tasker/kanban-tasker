using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Shared.Services;

public interface IWorkspaceTagCatalogService
{
    Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(int workspaceId, CancellationToken cancellationToken = default);
    Task<TaskTagDto> SaveTagAsync(int workspaceId, TaskTagDto tag, CancellationToken cancellationToken = default);
    Task DeleteTagAsync(int workspaceId, int tagId, CancellationToken cancellationToken = default);
}

public interface IWorkspaceTagCatalogChangedNotifier
{
    event EventHandler<int>? CatalogChanged;
    void NotifyChanged(int workspaceId);
}
