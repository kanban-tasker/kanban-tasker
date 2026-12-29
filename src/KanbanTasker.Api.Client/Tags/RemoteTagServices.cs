using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Api.Client;

public sealed class RemoteTagServices(
    KanbanApiClient apiClient,
    IWorkspaceContext workspaceContext) : ITagServices
{
    public IReadOnlyList<TaskTagDto> GetTags() =>
        apiClient.GetTagsAsync(WorkspaceId).GetCloudResult();

    public RowOpResult<TaskTagDto> SaveTag(TaskTagDto tag)
    {
        var saved = apiClient.SaveTagAsync(WorkspaceId, tag).GetCloudResult();
        return new RowOpResult<TaskTagDto>(saved) { Success = true };
    }

    public RowOpResult DeleteTag(int id, bool removeFromTasks)
    {
        apiClient.DeleteTagAsync(WorkspaceId, id, removeFromTasks).WaitCloud();
        return new RowOpResult { Success = true };
    }

    public IReadOnlyList<TaskTagDto> UpsertTagNames(IEnumerable<string> names)
    {
        foreach (var name in names.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            SaveTag(new TaskTagDto { Name = name.Trim() });
        }

        return GetTags();
    }

    private int WorkspaceId => RemoteWorkspaceGuard.RequireCurrentWorkspaceId(workspaceContext);
}
