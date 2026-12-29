using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private sealed record CardReceiptWindow(BoardColumnTaskPages Column, IReadOnlyList<TaskSummaryDto> Rows,
        long CountDelta, bool HeadEvicted, bool TailEvicted);

    private bool ProjectCardMoveReceipt(MoveTaskResultDto receipt, KanbanCardMoveRequest request)
    {
        if (receipt.RequiresColumnRefresh) return false;
        var effective = BoardTaskPages.UsesEffectiveColumns;
        if (effective && request.SourceColumnId == 0) return false;
        var source = BoardTaskPages.Columns.FirstOrDefault(column => (!effective || request.SourceColumnId is null
            || column.Summary.Id == request.SourceColumnId) && column.Tasks.Items.Any(row => row.Id == request.TaskId));
        var target = BoardTaskPages.Columns.FirstOrDefault(column => effective ? column.Summary.Id == request.TargetColumnId
            : NormalizeCategory(column.Summary.Name).Equals(NormalizeCategory(receipt.Task.Category), StringComparison.OrdinalIgnoreCase));
        if (source is null || !effective && target is null) return false;
        var original = source.Tasks.Items.Single(row => row.Id == request.TaskId);
        var originallyUnmapped = effective && source.Summary.Id == BoardTaskPages.FirstConfiguredColumnId
            && !string.Equals(original.Category, source.Summary.Name, StringComparison.Ordinal);
        var changed = receipt.AffectedTasks.ToDictionary(row => row.Id);
        var projections = new List<CardReceiptWindow>();
        foreach (var column in BoardTaskPages.Columns)
        {
            var beforeMember = effective ? string.Equals(original.Category, column.Summary.Name, StringComparison.Ordinal)
                || originallyUnmapped && column.Summary.Id == BoardTaskPages.FirstConfiguredColumnId : ReferenceEquals(column, source);
            var afterMember = effective ? column.Summary.Id > 0 && string.Equals(receipt.Task.Category, column.Summary.Name, StringComparison.Ordinal)
                : ReferenceEquals(column, target);
            if (!beforeMember && !afterMember
                && !column.Tasks.Items.Any(row => changed.ContainsKey(row.Id))) continue;
            var rows = column.Tasks.Items.Where(row => row.Id != request.TaskId)
                .Select(row => changed.TryGetValue(row.Id, out var order)
                    ? row with { PositionKey = order.PositionKey } : row).ToList();
            if (afterMember)
            {
                // A duplicate-name owner may retain another task interval. Never
                // place an off-window receipt at a guessed local array index.
                if (effective && !ReferenceEquals(column, target) && rows.Count > 0
                    && !rows.Any(row => row.Id == request.BeforeTaskId || row.Id == request.AfterTaskId)) return false;
                var index = ReceiptInsertionIndex(rows, request);
                rows.Insert(index, original with
                {
                    Category = receipt.Task.Category,
                    PositionKey = receipt.Task.PositionKey,
                    Tags = receipt.Task.Tags,
                    TagDisplay = receipt.Task.TagDisplay
                        ?? (receipt.Task.Tags == original.Tags ? original.TagDisplay : null)
                });
            }
            var retained = column.Tasks.PrepareReceiptProjection(rows);
            if (retained is null) return false;
            var delta = (afterMember ? 1 : 0) - (beforeMember ? 1 : 0);
            projections.Add(new(column, retained, delta, retained.FirstOrDefault()?.Id != rows.FirstOrDefault()?.Id,
                retained.LastOrDefault()?.Id != rows.LastOrDefault()?.Id));
        }
        // No await or state publication between validation and the complete commit.
        foreach (var projection in projections)
        {
            projection.Column.Tasks.ApplyReceiptProjection(projection.Rows, projection.CountDelta,
                projection.HeadEvicted, projection.TailEvicted);
            projection.Column.Summary = projection.Column.Summary with
                { TaskCount = Math.Max(0, projection.Column.Summary.TaskCount + projection.CountDelta) };
            projection.Column.NeedsViewportRestore |= projection.HeadEvicted || projection.TailEvicted;
        }
        return true;
    }

    private static int ReceiptInsertionIndex(IReadOnlyList<TaskSummaryDto> rows, KanbanCardMoveRequest request)
    {
        var index = request.BeforeTaskId is { } before ? rows.ToList().FindIndex(row => row.Id == before) : -1;
        if (index < 0 && request.AfterTaskId is { } after)
        {
            var preceding = rows.ToList().FindIndex(row => row.Id == after);
            if (preceding >= 0) index = preceding + 1;
        }
        return index < 0 ? Math.Clamp(request.NewIndex, 0, rows.Count) : index;
    }
}
