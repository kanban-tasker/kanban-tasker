using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;

namespace KanbanTasker.Shared.Services;

public interface ITagServices
{
    IReadOnlyList<TaskTagDto> GetTags();
    RowOpResult<TaskTagDto> SaveTag(TaskTagDto tag);
    RowOpResult DeleteTag(int id, bool removeFromTasks);
    IReadOnlyList<TaskTagDto> UpsertTagNames(IEnumerable<string> names);
}
