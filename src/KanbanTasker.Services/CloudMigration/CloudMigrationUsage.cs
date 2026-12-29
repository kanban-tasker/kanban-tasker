using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Services.CloudMigration;

public static class CloudMigrationUsage
{
    public static LocalCloudMigrationAnalysis Count(IEnumerable<WorkspaceImportRequestDto> exports)
    {
        var result = new LocalCloudMigrationAnalysis();
        foreach (var workspace in exports.Where(item => item.Workspace.ArchivedAt is null))
        {
            var boards = workspace.Boards.Where(item => item.ArchivedAt is null).Select(item => item.Id).ToHashSet();
            var lists = workspace.Lists.Where(item => item.ArchivedAt is null).Select(item => item.Id).ToHashSet();
            result.WorkspaceCount++;
            result.BoardCount += boards.Count;
            result.TaskCount += workspace.Tasks.Count(item => boards.Contains(item.BoardId) && !item.IsArchived && item.ArchivedAt is null);
            result.ListCount += lists.Count;
            result.ListItemCount += workspace.ListItems.Count(item => lists.Contains(item.ListId) && item.ArchivedAt is null);
            // Attachments in archived children are still preserved and must be transferable.
            result.AttachmentCount += workspace.AttachmentCount;
        }
        return result;
    }
}
