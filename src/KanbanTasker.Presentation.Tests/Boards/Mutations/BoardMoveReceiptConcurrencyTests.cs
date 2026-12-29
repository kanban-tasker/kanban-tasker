using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void UnverifiedSavedWriteBlocksAllQueuedAttemptsUntilCoherentRecovery(bool sameCard, bool transportLost) => RunBoardUiTest(async () =>
    {
        var held = new TaskCompletionSource<MoveTaskResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;
        var model = PagedBoardModel(_ => { writes++; return held.Task; },
            columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 2), MoveColumn(2, "Done", 0), MoveColumn(3, "Review", 0)], null, "v1", 3)),
            taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>(Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]).ColumnGroup == "OPEN"
                ? [MoveSummary("Open"), MoveSummary("Open") with { Id = 88 }] : [], null, "v1", 2)));
        await model.InitializeAsync();
        var first = model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Open", TargetColumn = "Done" });
        var second = model.PersistCustomCardMoveAsync(new() { TaskId = sameCard ? 77 : 88, SourceColumn = sameCard ? "Done" : "Open", TargetColumn = "Review" });
        var third = model.PersistCustomCardMoveAsync(new() { TaskId = sameCard ? 77 : 88, SourceColumn = "Review", TargetColumn = "Open" });
        Assert.Equal(1, writes);
        if (transportLost) held.SetException(new HttpRequestException("Connection lost after dispatch"));
        else held.SetResult(new() { Task = new() { Id = 77, BoardId = 7, Category = "Done" }, ClientMoveId = "wrong-attempt" });
        Assert.True(await first);
        Assert.False(await second);
        Assert.False(await third);
        Assert.Equal(1, writes);
        Assert.True(model.HasPendingCardMove(77));
        Assert.Equal("Done", model.BoardColumns.Single(column => column.Cards.Any(card => card.Id == "77")).Name);
        Assert.False(await model.PersistCustomCardMoveAsync(new() { TaskId = 88, SourceColumn = "Open", TargetColumn = "Review" }));
        model.MoveTaskToTop(77);
        Assert.Equal(1, writes);
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.False(model.HasPendingCardMove(77));
        Assert.Equal("Open", model.BoardColumns.Single(column => column.Cards.Any(card => card.Id == "77")).Name);
        Assert.Equal(1, writes);
    });

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(402)]
    [InlineData(429)]
    public async Task CurrentTagDenialClearsProtectedBoardButThrottleRetainsRowsWithoutRetryLoops(int status)
    {
        var tagReads = 0;
        var model = PagedBoardModel(taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Open") with { Tags = "Far" }], null, "v1", 1)),
            tagRead: _ =>
            {
                tagReads++;
                return Task.FromException<IReadOnlyList<TaskTagDto>>(new KanbanApiException((HttpStatusCode)status, "Denied", "denied", retryAfter: TimeSpan.FromSeconds(125)));
            });
        await model.InitializeAsync();
        Assert.Equal(1, tagReads);
        if (status == 429)
        {
            Assert.True(model.HasBoardCooldownNotice);
            Assert.Empty(model.BoardVisibleLoadError);
            Assert.DoesNotContain("Tag colors could not", model.BoardFeedbackMessage);
            Assert.NotEmpty(model.BoardColumns);
            Assert.NotEmpty(model.TaskDetails);
            await model.LoadMoreBoardColumnsCommand.ExecuteAsync(null);
            Assert.Equal(1, tagReads);
        }
        else
        {
            Assert.True(model.BoardTaskPages.IsAccessDenied);
            Assert.Empty(model.BoardColumns);
            Assert.Empty(model.Board.Tasks);
            Assert.Empty(model.TaskDetails);
            Assert.False(model.IsPaneOpen);
        }
    }

    [Fact]
    public void LateTagDenialCannotClearReplacementOwnerProtectedRows() => RunBoardUiTest(async () =>
    {
        var tags = new TaskCompletionSource<IReadOnlyList<TaskTagDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = PagedBoardModel(taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Open") with { Tags = "Far" }], null, "v1", 1)),
            tagRead: _ => tags.Task);
        await model.InitializeAsync();
        var replacement = CreateProxy<ICompleteBoardPages>(method => method.Name switch
        {
            nameof(IClientBoardTaskSession.SupportsBoardTaskPagesAsync) => Task.FromResult(true),
            nameof(IClientBoardTaskSession.ReadEditorConfigurationAsync) => Task.FromResult(new BoardEditorConfiguration([], [])),
            nameof(IClientBoardTaskPageReader.ReadBoardColumnsPageAsync) => Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 1)], null, "replacement", 1)),
            nameof(IClientTaskPageReader.ReadTasksPageAsync) => Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Open") with { Id = 999 }], null, "replacement", 1)),
            _ => throw new InvalidOperationException(method.Name)
        });
        model.CancelPagedReads();
        model.ConfigureCloudPaging(replacement, 11, new(8, 2), () => true, action => action());
        await model.InitializeAsync();
        tags.SetException(new KanbanApiException(HttpStatusCode.Forbidden, "Old owner denied", "forbidden"));
        // Let the owned reader, guarded adapter and fire-and-forget color coordinator
        // finish their stale-owner continuations before tearing down the fake UI context.
        await Task.Delay(25);
        Assert.False(model.BoardTaskPages.IsAccessDenied);
        Assert.Equal("999", Assert.Single(model.BoardColumns[0].Cards).Id);
        Assert.Empty(model.LoadErrorMessage);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QueuedSameCardAttemptUsesFirstReceiptProofAndPreservesSavedPlacementOnFailure(bool secondFails) => RunBoardUiTest(async () =>
    {
        var firstPost = new TaskCompletionSource<MoveTaskResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;
        var proofs = 0;
        string? firstMoveId = null;
        var model = PagedBoardModel(_ =>
        {
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            writes++;
            if (writes == 1)
            {
                firstMoveId = request.ClientMoveId;
                return firstPost.Task;
            }
            Assert.Equal("v2", request.CollectionVersion);
            return secondFails
                ? Task.FromException<MoveTaskResultDto>(new KanbanApiException(HttpStatusCode.Conflict, "Changed", "paging_collection_changed"))
                : Task.FromResult(new MoveTaskResultDto { Task = new() { Id = 77, BoardId = 7, Category = "Review" }, ClientMoveId = request.ClientMoveId });
        }, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 1), MoveColumn(2, "Done", 0), MoveColumn(3, "Review", 0)], null, "v1", 3)),
            taskRead: _ =>
            {
                var page = Assert.IsType<PageRequest>(TestProxy.CurrentArguments![2]);
                var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments[1]);
                if (page.PageSize == 3)
                {
                    proofs++;
                    return Task.FromResult(new PageDto<TaskSummaryDto>([], null, "v2", 0));
                }
                return Task.FromResult(new PageDto<TaskSummaryDto>(query.ColumnGroup == "OPEN" ? [MoveSummary("Open")] : [], null, "v1", 1));
            });
        await model.InitializeAsync();
        var first = model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Open", TargetColumn = "Done" });
        var second = model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Done", TargetColumn = "Review" });
        Assert.Equal(1, writes);
        firstPost.SetResult(new() { Task = new() { Id = 77, BoardId = 7, Category = "Done" }, ClientMoveId = firstMoveId! });
        Assert.True(await first);
        Assert.Equal(!secondFails, await second);
        Assert.Equal(2, writes);
        Assert.Equal(1, proofs);
        Assert.True(model.HasPendingCardMove(77));
        Assert.Equal(secondFails ? "Done" : "Review", model.BoardColumns.Single(column => column.Cards.Any(card => card.Id == "77")).Name);
        Assert.Equal(1, model.BoardColumns.Sum(column => column.Cards.Count(card => card.Id == "77")));
    });

    [Fact]
    public void PreWriteFreshPairCannotRetireReceiptSubmittedAgainstThatPairRevision() => RunBoardUiTest(async () =>
    {
        var heldPost = new TaskCompletionSource<MoveTaskResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;
        var phase = 0;
        string? secondMoveId = null;
        var model = PagedBoardModel(_ =>
        {
            writes++;
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            if (writes == 1)
            {
                phase = 1;
                return Task.FromResult(new MoveTaskResultDto { Task = new() { Id = 77, BoardId = 7, Category = "Done" }, ClientMoveId = request.ClientMoveId });
            }
            Assert.Equal("v2", request.CollectionVersion);
            secondMoveId = request.ClientMoveId;
            return heldPost.Task;
        }, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
            [MoveColumn(1, "Open", phase == 0 ? 1 : 0), MoveColumn(2, "Done", phase == 1 ? 1 : 0), MoveColumn(3, "Review", phase == 2 ? 1 : 0)],
            null, $"v{phase + 1}", 3)), taskRead: _ =>
            {
                var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
                var category = phase == 0 ? "Open" : phase == 1 ? "Done" : "Review";
                return Task.FromResult(new PageDto<TaskSummaryDto>(query.ColumnGroup == category.ToUpperInvariant() ? [MoveSummary(category)] : [], null, $"v{phase + 1}", 1));
            });
        await model.InitializeAsync();
        Assert.True(await model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Open", TargetColumn = "Done" }));
        var second = model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Done", TargetColumn = "Review" });
        Assert.Equal(2, writes);
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.Equal("v2", model.BoardTaskPages.Catalog.CollectionVersion);
        phase = 2;
        heldPost.SetResult(new() { Task = new() { Id = 77, BoardId = 7, Category = "Review" }, ClientMoveId = secondMoveId! });
        Assert.True(await second);
        Assert.True(model.HasPendingCardMove(77));
        Assert.Equal("Review", model.BoardColumns.Single(column => column.Cards.Any(card => card.Id == "77")).Name);
        Assert.Equal(1, model.BoardColumns.Single(column => column.Name == "Review").TotalCount);
        Assert.Equal(0, model.BoardColumns.Single(column => column.Name == "Done").TotalCount);
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.False(model.HasPendingCardMove(77));
        Assert.Equal("Review", model.BoardColumns.Single(column => column.Cards.Any(card => card.Id == "77")).Name);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LatePostCompletionCannotPublishAcrossQueryReplacementOrAba(bool aba, bool success) => RunBoardUiTest(async () =>
    {
        var post = new TaskCompletionSource<MoveTaskResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? moveId = null;
        var model = PagedBoardModel(_ =>
        {
            moveId = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]).ClientMoveId;
            return post.Task;
        }, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 1), MoveColumn(2, "Done", 0)], null, "v1", 2)),
            taskRead: _ =>
            {
                var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
                return Task.FromResult(new PageDto<TaskSummaryDto>(query.Query.Length == 0 && query.ColumnGroup == "OPEN" ? [MoveSummary("Open")] : [], null, "v1", 1));
            });
        await model.InitializeAsync();
        var moving = model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Open", TargetColumn = "Done" });
        model.SearchQuery = "replacement";
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        if (aba)
        {
            model.SearchQuery = string.Empty;
            await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        }
        if (success) post.SetResult(new() { Task = new() { Id = 77, BoardId = 7, Category = "Done" }, ClientMoveId = moveId! });
        else post.SetException(new KanbanApiException(HttpStatusCode.Conflict, "Old conflict", "paging_collection_changed"));
        Assert.Equal(success, await moving);
        model.CancelPendingCardQuery();
        await Task.Delay(25);
        Assert.Empty(model.LoadErrorMessage);
        Assert.False(model.HasPendingCardMove(77));
        Assert.Empty(model.BoardColumns.Single(column => column.Name == "Done").Cards);
        Assert.Equal(aba ? 1 : 0, model.BoardColumns.Sum(column => column.Cards.Count));
    });
}
