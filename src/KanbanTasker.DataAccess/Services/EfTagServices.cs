using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.DataAccess.Services;

public sealed class EfTagServices(
    ITagRepository tagRepository,
    IWorkspaceContext workspaceContext) : ITagServices
{
    public ITagServices ForWorkspace(int workspaceId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workspaceId);
        return new EfTagServices(tagRepository, new FixedWorkspaceContext(workspaceId));
    }

    public IReadOnlyList<TaskTagDto> GetTags() => tagRepository.GetAll(workspaceContext.CurrentWorkspaceId);

    public IReadOnlyList<TaskTagDto> GetTags(int workspaceId) => tagRepository.GetAll(workspaceId);

    public RowOpResult<TaskTagDto> SaveTag(TaskTagDto tag)
    {
        var validationError = ValidateName(tag.Name);
        if (validationError != null)
        {
            return new RowOpResult<TaskTagDto>(tag) { Success = false, ErrorMessage = validationError };
        }

        tag.WorkspaceId = workspaceContext.CurrentWorkspaceId;
        var saved = tagRepository.Save(tag);
        return new RowOpResult<TaskTagDto>(saved) { Success = true };
    }

    public RowOpResult<TaskTagDto> SaveTag(int workspaceId, TaskTagDto tag)
    {
        var validationError = ValidateName(tag.Name);
        if (validationError != null)
        {
            return new RowOpResult<TaskTagDto>(tag) { Success = false, ErrorMessage = validationError };
        }

        tag.WorkspaceId = workspaceId;
        var saved = tagRepository.Save(tag);
        return new RowOpResult<TaskTagDto>(saved) { Success = true };
    }

    public RowOpResult DeleteTag(int id, bool removeFromTasks)
    {
        tagRepository.Delete(id, removeFromTasks);
        return new RowOpResult { Success = true };
    }

    public RowOpResult DeleteTag(int workspaceId, int id, bool removeFromTasks)
    {
        var tag = tagRepository.GetAll(workspaceId).FirstOrDefault(item => item.Id == id);
        if (tag == null)
        {
            return new RowOpResult { Success = true };
        }

        tagRepository.Delete(id, removeFromTasks);
        return new RowOpResult { Success = true };
    }

    public IReadOnlyList<TaskTagDto> UpsertTagNames(IEnumerable<string> names) =>
        tagRepository.UpsertNames(names, workspaceContext.CurrentWorkspaceId);

    private static string? ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Tag name is required.";
        }

        return name.Trim().Length > 120
            ? "Tag names can contain at most 120 characters."
            : null;
    }
}
