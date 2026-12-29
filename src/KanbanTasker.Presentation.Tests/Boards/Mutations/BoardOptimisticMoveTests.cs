using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Fact]
    public async Task PagedReconciliationDoesNotSnapAnOptimisticCardBackDuringMoveOrRefresh()
    {
        var pending = new TaskCompletionSource<MoveTaskResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshPage = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var serverMoved = false;
        var model = PagedBoardModel(method => method.Name == nameof(IClientBoardTaskSession.MoveOwnedTaskAsync)
            ? pending.Task : throw new InvalidOperationException(method.Name),
            columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
                [MoveColumn(1, "Open", serverMoved ? 0 : 1), MoveColumn(2, "Done", serverMoved ? 1 : 0)],
                null, serverMoved ? "v2" : "v1", 2)),
            taskRead: _ =>
            {
                var destination = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]).ColumnGroup == "DONE";
                if (serverMoved && destination)
                {
                    refreshStarted.TrySetResult();
                    return refreshPage.Task;
                }
                return Task.FromResult(new PageDto<TaskSummaryDto>(!destination && !serverMoved ? [MoveSummary("Open")] : [],
                    null, serverMoved ? "v2" : "v1", !destination && !serverMoved ? 1 : 0));
            });
        await model.InitializeAsync();
        var source = model.BoardColumns[0];
        var target = model.BoardColumns[1];
        var card = Assert.Single(source.Cards);
        source.Cards.Remove(card);
        card.Category = "Done";
        target.Cards.Add(card);
        var snappedBack = false;
        source.Cards.CollectionChanged += (_, _) => snappedBack |= source.Cards.Any(row => row.Id == "77");
        var moving = model.PersistCustomCardMoveAsync(new KanbanCardMoveRequest
        {
            TaskId = 77, SourceColumn = "Open", TargetColumn = "Done", NewIndex = 0
        });
        Assert.Same(card, Assert.Single(target.Cards));
        Assert.True(source.HasNoCards);
        Assert.False(target.HasNoCards);
        Assert.True(model.HasPendingCardMove(77));
        // Unrelated state publication during HTTP must not restore old server placement.
        await model.LoadMoreBoardColumnsCommand.ExecuteAsync(null);
        Assert.Same(card, Assert.Single(target.Cards));
        serverMoved = true;
        pending.SetResult(new() { Task = new() { Id = 77, BoardId = 7, Category = "Done" } });
        Assert.True(await moving);
        var recovery = model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        await refreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(card, Assert.Single(target.Cards));
        Assert.Empty(source.Cards);
        refreshPage.SetResult(new([MoveSummary("Done")], null, "v2", 1));
        await recovery;
        Assert.False(snappedBack);
        Assert.Empty(source.Cards);
        Assert.Equal("77", Assert.Single(target.Cards).Id);
        Assert.False(model.HasPendingCardMove(77));
    }

    [Fact]
    public async Task ReplacingSearchDuringAHeldMoveDoesNotInjectTheCardIntoNonmatchingResults()
    {
        var pending = new TaskCompletionSource<MoveTaskResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var moved = false;
        var model = PagedBoardModel(method => method.Name == nameof(IClientBoardTaskSession.MoveOwnedTaskAsync)
            ? pending.Task : throw new InvalidOperationException(method.Name),
            columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
                [MoveColumn(1, "Open", 0), MoveColumn(2, "Done", 0)], null, moved ? "v2" : "v1", 2)),
            taskRead: _ =>
            {
                var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
                var include = query.Query.Length == 0 && query.ColumnGroup == "OPEN";
                return Task.FromResult(new PageDto<TaskSummaryDto>(include ? [MoveSummary("Open")] : [],
                    null, moved ? "v2" : "v1", include ? 1 : 0));
            });
        await model.InitializeAsync();
        var generation = model.CardMoveOwnershipGeneration;
        var moving = model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Open", TargetColumn = "Done" });
        Assert.True(model.HasPendingCardMove(77));
        model.SearchQuery = "does not match";
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.True(model.CardMoveOwnershipGeneration > generation);
        Assert.All(model.BoardColumns, column => Assert.Empty(column.Cards));
        Assert.All(model.BoardColumns, column => Assert.Equal(0, column.TotalCount));
        model.SearchQuery = string.Empty;
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.Equal("77", Assert.Single(model.BoardColumns.Single(column => column.Name == "Open").Cards).Id);
        model.SearchQuery = "does not match";
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        moved = true;
        pending.SetResult(new());
        Assert.True(await moving);
        Assert.All(model.BoardColumns, column => Assert.Empty(column.Cards));
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.False(model.HasPendingCardMove(77));
    }

    [Fact]
    public async Task LostPostResponseHoldsUnknownPlacementUntilFreshReadOnlyRecovery()
    {
        var model = PagedBoardModel(method => method.Name == nameof(IClientBoardTaskSession.MoveOwnedTaskAsync)
            ? Task.FromException<MoveTaskResultDto>(new HttpRequestException("Unavailable"))
            : throw new InvalidOperationException(method.Name));
        await model.InitializeAsync();
        Assert.True(await model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Open", TargetColumn = "Open" }));
        Assert.True(model.HasPendingCardMove(77));
        Assert.Contains("outcome is unknown", model.LoadErrorMessage);
        Assert.False(await model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Open", TargetColumn = "Open" }));
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.False(model.HasPendingCardMove(77));
    }

    [Fact]
    public async Task SameColumnReorderDoesNotRetireTheOverlayAgainstTheOldRevision()
    {
        var pending = new TaskCompletionSource<MoveTaskResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshed = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var moved = false;
        var other = MoveSummary("Open") with { Id = 88, Title = "Other" };
        var model = PagedBoardModel(method => method.Name == nameof(IClientBoardTaskSession.MoveOwnedTaskAsync)
            ? pending.Task : throw new InvalidOperationException(method.Name),
            columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 2)], null, moved ? "v2" : "v1", 1)),
            taskRead: _ =>
            {
                if (!moved) return Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Open"), other], null, "v1", 2));
                refreshStarted.TrySetResult();
                return refreshed.Task;
            });
        await model.InitializeAsync();
        var column = Assert.Single(model.BoardColumns);
        column.Cards.Move(0, 1);
        var moving = model.PersistCustomCardMoveAsync(new()
        {
            TaskId = 77, SourceColumn = "Open", TargetColumn = "Open", OldIndex = 0, NewIndex = 1, AfterTaskId = 88
        });
        var wrongOrder = false;
        model.BoardTaskPages.Changed += (_, _) => wrongOrder |= column.Cards.Count == 2 && column.Cards[0].Id == "77";
        moved = true;
        pending.SetResult(new());
        Assert.True(await moving);
        var recovery = model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        await refreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { "88", "77" }, column.Cards.Select(card => card.Id));
        refreshed.SetResult(new([other, MoveSummary("Open") with { PositionKey = 2048 }], null, "v2", 2));
        await recovery;
        Assert.False(wrongOrder);
        Assert.Equal(new[] { "88", "77" }, column.Cards.Select(card => card.Id));
        Assert.False(model.HasPendingCardMove(77));
    }

    private static BoardColumnSummaryDto MoveColumn(int id, string name, long count) =>
        new(id, 7, name, name.ToUpperInvariant(), id, 0, 260, "", false, false, false, count) { DefaultCategory = "Open" };

    private static TaskSummaryDto MoveSummary(string category) =>
        new(77, 7, "Move fixture", "", category, 1024, "None", "", false, false,
            null, null, null, null, null, null, null, 0, 0, 0, 0, "None", "None", 0, "Open", null, []);
}
