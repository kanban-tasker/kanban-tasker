using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Tests;

internal static class CanonicalCollectionFixtures
{
    public static PageDto<BoardSummaryDto> Boards(IEnumerable<BoardDto> rows, int workspaceId = 11) =>
        new(rows.Select(row => new BoardSummaryDto(row.Id, row.WorkspaceId ?? workspaceId, row.Name,
            row.Notes, row.CreatedAt, row.ArchivedAt, row.Tasks.Count,
            new(row.Id, row.WorkspaceId ?? workspaceId, row.Name, row.Notes, row.CreatedAt, row.ArchivedAt))).ToArray(), null, "v1");

    public static PageDto<TaskListSummaryDto> Lists(IEnumerable<TaskListDto> rows, int workspaceId = 11) =>
        new(rows.Select(row => new TaskListSummaryDto(row.Id, row.WorkspaceId ?? workspaceId, row.Name,
            row.Notes, row.ColorHex, row.IconKey, row.SortOrder, row.CreatedAt, row.UpdatedAt, row.ArchivedAt, 0, 0,
            new(row.Id, row.WorkspaceId ?? workspaceId, row.Name, row.Notes, row.ColorHex, row.IconKey,
                row.SortOrder, row.CreatedAt, row.UpdatedAt, row.ArchivedAt))).ToArray(), null, "v1");

    public static PageDto<ConfiguredColumnDto> Columns(IEnumerable<ColumnDto> rows) =>
        new(rows.Select(row => new ConfiguredColumnDto(row.Id, row.BoardId, row.ColumnName, row.Position, row)).ToArray(), null, "v1");
}
