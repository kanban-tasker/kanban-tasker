using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Fact]
    public async Task ConcurrentFirstColumnCreationAndCommittedUnassignedMoveRecoverHeadersWithoutWriteReplay()
    {
        var configured = false;
        var moved = false;
        var writes = 0;
        var headerReads = 0;
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string Revision() => moved ? "v3" : configured ? "v2" : "v1";
        var model = PagedBoardModel(method =>
        {
            Assert.Equal(nameof(IClientBoardTaskSession.MoveOwnedTaskAsync), method.Name);
            writes++;
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            Assert.Equal(9, request.EffectiveColumnId);
            Assert.Equal("v2", request.CollectionVersion);
            moved = true;
            return Task.FromResult(new MoveTaskResultDto { Task = new() { Id = 77, BoardId = 7, Category = "Done", PositionKey = 1024 },
                ClientMoveId = request.ClientMoveId });
        }, effective: true, columnRead: _ =>
        {
            headerReads++;
            var anchor = TestProxy.CurrentArguments![4] as int?;
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>(configured ? [
                new(9, 7, "Done", "", 0, 0, 300, "", false, false, false, 1)
                    { DefaultCategory = "Done", FirstConfiguredColumnId = 9 }
            ] : [], null, Revision(), configured ? 1 : 0, IsAnchoredWindow: anchor.HasValue) { BoardColumnCounts = new(1) });
        }, taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary(moved ? "Done" : "Historical")], null, Revision(), 1)));
        await model.InitializeAsync();
        Assert.True(Assert.Single(model.BoardColumns).IsReadOnlyUnassigned);
        model.BoardTaskPages.Changed += (_, _) =>
        {
            if (model.BoardTaskPages.Catalog.CollectionVersion == "v3" && model.BoardColumns.Count == 1
                && model.BoardColumns[0].Id == 9 && model.BoardColumns[0].Cards.Count == 1 && !model.HasPendingCardMove(77))
                recovered.TrySetResult();
        };
        configured = true; // Another client creates the first configured destination.
        Assert.True(await model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Historical", SourceColumnId = 0,
            TargetColumn = "Done", TargetColumnId = 9 }));
        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, writes);
        Assert.Equal(3, headerReads); // Initial discovery, selected destination, one bounded header recovery.
        var column = Assert.Single(model.BoardColumns);
        Assert.False(column.IsReadOnlyUnassigned);
        Assert.Equal(1, column.TotalCount);
        Assert.Equal("77", Assert.Single(column.Cards).Id);
        Assert.False(model.HasPendingCardMove(77));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReceiptAndPendingCountsRespectExactAliasesAndTrueFirstUnmappedOwnership(bool unmapped)
    {
        var held = new TaskCompletionSource<MoveTaskResultDto>();
        MoveTaskRequestDto? submitted = null;
        var sourceCategory = unmapped ? "historical" : "Same";
        var model = PagedBoardModel(method =>
        {
            Assert.Equal(nameof(IClientBoardTaskSession.MoveOwnedTaskAsync), method.Name);
            submitted = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            return held.Task;
        }, effective: true, columnRead: _ =>
        {
            var anchor = TestProxy.CurrentArguments![4] as int?;
            var rows = Enumerable.Range(1, 3).Where(id => anchor is null || id == anchor)
                .Select(id => new BoardColumnSummaryDto(id, 7, id == 3 ? "Done" : "Same", "", id, 0, 300, "", false, false, false,
                    id == 3 || unmapped && id == 2 ? 0 : 1) { DefaultCategory = "Same", FirstConfiguredColumnId = 1 }).ToArray();
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>(rows, null, "v1", 3, IsAnchoredWindow: anchor.HasValue));
        }, taskRead: _ =>
        {
            var id = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]).EffectiveColumnId;
            return Task.FromResult(new PageDto<TaskSummaryDto>(id == 3 || unmapped && id == 2 ? [] : [MoveSummary(sourceCategory)],
                null, "v1", id == 3 || unmapped && id == 2 ? 0 : 1));
        });
        await model.InitializeAsync();
        var move = model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Same", SourceColumnId = 1,
            TargetColumn = "Done", TargetColumnId = 3 });
        Assert.NotNull(submitted);
        Assert.Equal(new long[] { 0, 0, 1 }, model.BoardColumns.Select(column => column.TotalCount));
        held.SetResult(new() { Task = new() { Id = 77, BoardId = 7, Category = "Done", PositionKey = 1024 },
            ClientMoveId = submitted.ClientMoveId });
        Assert.True(await move);
        Assert.Equal(new long[] { 0, 0, 1 }, model.BoardColumns.Select(column => column.TotalCount));
        Assert.All(model.BoardColumns.Take(2), column => Assert.Empty(column.Cards));
        Assert.Single(model.BoardColumns[2].Cards);
    }

    [Fact]
    public async Task TypedDuplicateDestinationNeverUsesLegacyGroupOrNameDrain()
    {
        var writes = 0;
        var model = PagedBoardModel(method =>
        {
            Assert.Equal(nameof(IClientBoardTaskSession.MoveOwnedTaskAsync), method.Name);
            writes++;
            var move = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            Assert.Equal(2, move.EffectiveColumnId);
            Assert.Null(move.ColumnGroup);
            Assert.Equal("Same", move.Category);
            return Task.FromResult(new MoveTaskResultDto { Task = new() { Id = 77, BoardId = 7, Category = "Same", PositionKey = 1024 }, ClientMoveId = move.ClientMoveId });
        }, effective: true, columnRead: _ =>
        {
            var anchor = TestProxy.CurrentArguments![4] as int?;
            var rows = Enumerable.Range(1, 2).Where(id => anchor is null || id == anchor)
                .Select(id => new BoardColumnSummaryDto(id, 7, "Same", "", id, 0, 300, "", false, false, false, 1)
                    { DefaultCategory = "Same", FirstConfiguredColumnId = 1 }).ToArray();
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>(rows, null, "v1", 2, IsAnchoredWindow: anchor.HasValue));
        }, taskRead: _ =>
        {
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
            Assert.Null(query.ColumnGroup);
            Assert.Contains(query.EffectiveColumnId, new int?[] { 1, 2 });
            return Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Same")], null, "v1", 1));
        });
        await model.InitializeAsync();
        Assert.Equal(new[] { 1, 2 }, model.BoardColumns.Select(column => column.Id));
        Assert.True(await model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Same", SourceColumnId = 1,
            TargetColumn = "Same", TargetColumnId = 2 }));
        Assert.Equal(1, writes);
        Assert.All(model.BoardColumns, column => { Assert.Equal(1, column.TotalCount); Assert.Single(column.Cards); });
    }

    [Fact]
    public async Task UnassignedSurfaceKeepsTaskDetailsAndRejectsOnlyUntypedColumnMove()
    {
        var writes = 0;
        var model = PagedBoardModel(_ => { writes++; throw new InvalidOperationException(); }, effective: true,
            columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>([], null, "v1", 0) { BoardColumnCounts = new(1) }),
            taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Historical")], null, "v1", 1)),
            metadata: new() { Id = 77, BoardId = 7, Category = "Historical", Description = "Details stay available" });
        await model.InitializeAsync();
        var column = Assert.Single(model.BoardColumns);
        Assert.True(column.IsReadOnlyUnassigned);
        Assert.Contains("Create a column", column.AddActionText);
        Assert.Equal("Historical", Assert.Single(model.Board.Tasks).Category);
        await model.EditTaskFromCardAsync(Assert.Single(column.Cards));
        Assert.True(model.IsPaneOpen);
        Assert.Equal("Details stay available", model.CurrentTask.Description);
        Assert.False(await model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Historical", TargetColumn = "Historical" }));
        Assert.Equal(0, writes);
        Assert.True(model.IsPaneOpen);
    }
}
