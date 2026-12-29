using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Workspaces;

/// <summary>New durable imports must describe a complete graph; never silently skip a dangling record.</summary>
internal static class WorkspaceImportGraphValidator
{
    public static void Validate(WorkspaceImportRequestDto payload)
    {
        Require(payload.Workspace.ArchivedAt is null);
        var boards = Ids(payload.Boards, row => row.Id);
        var tasks = Ids(payload.Tasks, row => row.Id);
        var lists = Ids(payload.Lists, row => row.Id);
        _ = Ids(payload.Columns, row => row.Id);
        _ = Ids(payload.Steps, row => row.Id);
        _ = Ids(payload.ActivityEntries, row => row.Id);
        _ = Ids(payload.NoteVersions, row => row.Id);
        _ = Ids(payload.Dependencies, row => row.Id);
        _ = Ids(payload.Tags, row => row.Id);
        var listItems = Ids(payload.ListItems, row => row.Id);
        _ = Ids(payload.Attachments, row => row.Id);
        Require(payload.Columns.All(row => boards.Contains(row.BoardId)));
        Require(payload.Tasks.All(row => boards.Contains(row.BoardId) &&
            (row.RecurrenceSourceTaskId is null || tasks.Contains(row.RecurrenceSourceTaskId.Value))));
        Require(payload.Steps.All(row => tasks.Contains(row.TaskId)));
        Require(payload.ActivityEntries.All(row => tasks.Contains(row.TaskId) && row.DeletedAt is null));
        Require(payload.NoteVersions.All(row => tasks.Contains(row.TaskId)));
        Require(payload.Dependencies.All(row => tasks.Contains(row.BlockingTaskId) && tasks.Contains(row.BlockedTaskId)));
        Require(payload.ListItems.All(row => lists.Contains(row.ListId) &&
            (row.RecurrenceSourceItemId is null || listItems.Contains(row.RecurrenceSourceItemId.Value))));
        Require(payload.Attachments.Count == 0); // Local file manifests must never be uploaded to the API.
        Require(payload.AttachmentCount >= 0);
    }

    private static HashSet<int> Ids<T>(IReadOnlyList<T>? rows, Func<T, int> getId)
    {
        Require(rows is not null);
        var ids = new HashSet<int>();
        foreach (var row in rows!)
        {
            Require(row is not null);
            var id = getId(row);
            Require(id > 0 && ids.Add(id));
        }
        return ids;
    }

    private static void Require(bool condition)
    {
        if (!condition)
            throw new WorkspaceException(WorkspaceException.ImportInvalid,
                "The saved workspace graph is incomplete or ambiguous. No data was imported.");
    }
}
