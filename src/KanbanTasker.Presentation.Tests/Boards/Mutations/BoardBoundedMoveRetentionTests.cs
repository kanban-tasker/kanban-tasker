using System.Collections;
using System.Reflection;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReceiptProjectionRefusalLeavesEveryColumnUnchanged(bool requiresColumnRefresh)
    {
        var rows = new Dictionary<string, TaskSummaryDto[]>
        {
            ["Open"] = Enumerable.Range(1, 300).Select(id => MoveSummary("Open") with { Id = id }).ToArray(),
            ["Done"] = Enumerable.Range(1001, 300).Select(id => MoveSummary("Done") with { Id = id }).ToArray()
        };
        var model = PagedBoardModel(columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
            [MoveColumn(1, "Open", 300), MoveColumn(2, "Done", 300)], null, "v1", 2)),
            taskRead: _ =>
            {
                var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
                var page = Assert.IsType<PageRequest>(TestProxy.CurrentArguments[2]);
                var source = rows[query.ColumnGroup == "OPEN" ? "Open" : "Done"];
                var offset = page.Cursor is null ? 0 : int.Parse(page.Cursor);
                var items = source.Skip(offset).Take(page.PageSize).ToArray();
                return Task.FromResult(new PageDto<TaskSummaryDto>(items,
                    offset + items.Length < source.Length ? (offset + items.Length).ToString() : null, "v1", 300));
            });
        await model.InitializeAsync();
        foreach (var column in model.BoardColumns)
            while (column.Cards.Count < 300) await column.LoadMoreCommand!.ExecuteAsync(null);
        var target = model.BoardColumns.Single(column => column.Name == "Done");
        if (!requiresColumnRefresh)
        {
            target.ViewportTaskId = 1300;
            target.Cards[0].IsOpenInEditor = true;
        }
        var before = model.BoardTaskPages.Columns.Select(column => column.Tasks.Items.ToArray()).ToArray();
        var projection = model.GetType().GetMethod("ProjectCardMoveReceipt", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var accepted = Assert.IsType<bool>(projection.Invoke(model,
        [new MoveTaskResultDto { RequiresColumnRefresh = requiresColumnRefresh,
            Task = new() { Id = 1, BoardId = 7, Category = "Done", PositionKey = 1500 } },
            new KanbanCardMoveRequest { TaskId = 1, SourceColumn = "Open", TargetColumn = "Done", NewIndex = 1 }]));

        Assert.False(accepted); // Either unsafe retention or unknown rebalance ranks prohibit partial publication.
        for (var index = 0; index < before.Length; index++)
        {
            var column = model.BoardTaskPages.Columns[index];
            Assert.Equal(before[index], column.Tasks.Items);
            Assert.Equal(300, column.Tasks.TotalCount);
            Assert.Equal(300, column.Summary.TaskCount);
            Assert.Equal("v1", column.Tasks.CollectionVersion);
        }
        Assert.Equal("Open", model.BoardColumns.Single(column => column.Cards.Any(card => card.Id == "1")).Name);
    }

    [Fact]
    public async Task SixHundredDistinctReceiptsRemainBoundedAndNeverRestampServerRevision()
    {
        var rows = new Dictionary<string, List<TaskSummaryDto>>
        {
            ["Open"] = Enumerable.Range(1, 1000).Select(id => MoveSummary("Open") with { Id = id }).ToList(),
            ["Done"] = Enumerable.Range(10001, 1000).Select(id => MoveSummary("Done") with { Id = id }).ToList()
        };
        var revision = 1;
        var writes = 0;
        var proofs = 0;
        var model = PagedBoardModel(method =>
        {
            Assert.Equal(nameof(IClientBoardTaskSession.MoveOwnedTaskAsync), method.Name);
            var id = Assert.IsType<int>(TestProxy.CurrentArguments![2]);
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments[3]);
            Assert.Equal($"v{revision}", request.CollectionVersion);
            var moved = rows["Open"].Single(row => row.Id == id);
            rows["Open"].Remove(moved);
            rows["Done"].Insert(rows["Done"].FindIndex(row => row.Id == request.BeforeTaskId), moved with { Category = "Done" });
            writes++;
            revision++;
            return Task.FromResult(new MoveTaskResultDto { Task = new() { Id = id, BoardId = 7, Category = "Done" },
                ClientMoveId = request.ClientMoveId });
        }, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
            [MoveColumn(1, "Open", rows["Open"].Count), MoveColumn(2, "Done", rows["Done"].Count)], null, $"v{revision}", 2)),
        taskRead: _ =>
        {
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
            var page = Assert.IsType<PageRequest>(TestProxy.CurrentArguments[2]);
            var source = rows[query.ColumnGroup == "OPEN" ? "Open" : "Done"];
            var offset = page.Cursor is null ? 0 : int.Parse(page.Cursor);
            if (query.AnchorTaskId is { } anchor) offset = source.FindIndex(row => row.Id == anchor);
            if (page.PageSize == 3) proofs++;
            var items = source.Skip(offset).Take(page.PageSize).ToArray();
            return Task.FromResult(new PageDto<TaskSummaryDto>(items,
                offset + items.Length < source.Count ? (offset + items.Length).ToString() : null,
                $"v{revision}", source.Count, IsAnchoredWindow: query.AnchorTaskId.HasValue));
        });
        await model.InitializeAsync();
        foreach (var column in model.BoardColumns)
            while (column.Cards.Count < 300) await column.LoadMoreCommand!.ExecuteAsync(null);
        for (var index = 0; index < 600; index++)
        {
            var source = model.BoardColumns.Single(column => column.Name == "Open");
            if (source.Cards.Count < 2)
            {
                await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
                source = model.BoardColumns.Single(column => column.Name == "Open");
                while (source.Cards.Count < 300) await source.LoadMoreCommand!.ExecuteAsync(null);
            }
            var target = model.BoardColumns.Single(column => column.Name == "Done");
            source.ViewportTaskId = int.Parse(source.Cards[0].Id);
            target.ViewportTaskId = int.Parse(target.Cards[0].Id);
            var movedId = int.Parse(source.Cards[0].Id);
            var before = int.Parse(target.Cards[1].Id);
            Assert.True(await model.PersistCustomCardMoveAsync(new KanbanCardMoveRequest
            {
                TaskId = movedId, SourceColumn = "Open", TargetColumn = "Done", NewIndex = 1,
                AfterTaskId = int.Parse(target.Cards[0].Id), BeforeTaskId = before
            }), $"Move {index}: {model.LoadErrorMessage}");
            Assert.All(model.BoardColumns, column => Assert.InRange(column.Cards.Count, 0, 300));
            Assert.All(model.BoardTaskPages.Columns, column =>
            {
                Assert.InRange(column.Tasks.Items.Count, 0, 300);
                Assert.Equal(model.BoardTaskPages.Catalog.CollectionVersion, column.Tasks.CollectionVersion);
            });
            Assert.Equal(rows["Open"].Count, source.TotalCount);
            Assert.Equal(rows["Done"].Count, target.TotalCount);
            Assert.Equal(movedId.ToString(), target.Cards[1].Id);
            Assert.Equal(1, model.BoardColumns.Sum(column => column.Cards.Count(card => card.Id == movedId.ToString())));
            foreach (var name in new[] { "_pagedCards", "_pendingCardMoves", "_savedCardMoveReceipts" })
            {
                var retained = (IDictionary)model.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(model)!;
                Assert.InRange(retained.Count, 0, name == "_pagedCards" ? 600 : 300);
            }
        }
        Assert.Equal(600, writes);
        Assert.InRange(proofs, 590, 600);
        Assert.Empty(model.LoadErrorMessage);
    }
}
