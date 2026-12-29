using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Theory]
    [InlineData(200)]
    [InlineData(403)]
    [InlineData(429)]
    public void CommittedRebalanceRecoversAutomaticallyBeforeQueuedMoves(int recoveryStatus) => RunBoardUiTest(async () =>
    {
        var freshCatalog = new TaskCompletionSource<PageDto<BoardColumnSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recoveryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var category = "Open";
        var revision = 1;
        var catalogs = 0;
        var writes = 0;
        var taskReads = 0;
        var model = PagedBoardModel(method =>
        {
            Assert.Equal(nameof(IClientBoardTaskSession.MoveOwnedTaskAsync), method.Name);
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            Assert.Equal($"v{revision}", request.CollectionVersion);
            writes++;
            category = request.Category;
            revision++;
            return Task.FromResult(new MoveTaskResultDto
            {
                Task = new() { Id = 77, BoardId = 7, Category = category, PositionKey = 1024 },
                ClientMoveId = request.ClientMoveId, CollectionVersion = $"v{revision}",
                RequiresColumnRefresh = writes == 1,
                AffectedTasks = [new() { Id = 77, Category = category, PositionKey = 1024 }]
            });
        }, columnRead: _ =>
        {
            catalogs++;
            if (catalogs > 1) { recoveryStarted.TrySetResult(); return freshCatalog.Task; }
            return Task.FromResult(Catalog());
        }, taskRead: _ =>
        {
            taskReads++;
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
            var include = query.ColumnGroup == category.ToUpperInvariant();
            return Task.FromResult(new PageDto<TaskSummaryDto>(include ? [MoveSummary(category)] : [],
                null, $"v{revision}", include ? 1 : 0));
        });
        await model.InitializeAsync();
        var source = model.BoardColumns.Single(column => column.Name == "Open");
        var destination = model.BoardColumns.Single(column => column.Name == "Done");
        var card = Assert.Single(source.Cards);
        var snappedBack = false;
        var returnMoveRequested = false;
        source.Cards.CollectionChanged += (_, _) => snappedBack |= !returnMoveRequested && source.Cards.Any(row => row.Id == "77");
        Assert.True(await model.PersistCustomCardMoveAsync(new KanbanCardMoveRequest
            { TaskId = 77, SourceColumn = "Open", TargetColumn = "Done" }));
        await recoveryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(source.Cards);
        Assert.Same(card, Assert.Single(destination.Cards));
        Assert.Empty(model.LoadErrorMessage);
        Assert.Equal(1, writes);
        returnMoveRequested = true;
        var nextMove = model.PersistCustomCardMoveAsync(new KanbanCardMoveRequest
            { TaskId = 77, SourceColumn = "Done", TargetColumn = "Open" });
        Assert.False(nextMove.IsCompleted);
        Assert.Empty(model.LoadErrorMessage);
        Assert.Equal(1, writes);
        if (recoveryStatus == 200) freshCatalog.SetResult(Catalog());
        else freshCatalog.SetException(new KanbanApiException((HttpStatusCode)recoveryStatus,
            "Read failed", recoveryStatus == 429 ? "rate_limited" : "forbidden",
            retryAfter: recoveryStatus == 429 ? TimeSpan.FromSeconds(125) : null));
        Assert.Equal(recoveryStatus == 200, await nextMove);
        await WaitForAutomaticBoardRecoveryAsync(model);
        Assert.Equal(recoveryStatus == 200 ? 2 : 1, writes);
        Assert.Equal(2, catalogs);
        Assert.True(taskReads <= 5, $"Recovery made {taskReads} task reads.");
        Assert.False(snappedBack);
        if (recoveryStatus == 403) Assert.Empty(model.BoardColumns);
        else if (recoveryStatus == 429)
        {
            Assert.Same(card, Assert.Single(destination.Cards));
            Assert.Empty(source.Cards);
            Assert.True(model.HasBoardCooldownNotice);
        }
        else
        {
            Assert.Same(card, Assert.Single(source.Cards));
            Assert.Empty(destination.Cards);
            Assert.Empty(model.LoadErrorMessage);
        }

        PageDto<BoardColumnSummaryDto> Catalog() => new(
            [MoveColumn(1, "Open", category == "Open" ? 1 : 0), MoveColumn(2, "Done", category == "Done" ? 1 : 0)],
            null, $"v{revision}", 2);
    });
}
