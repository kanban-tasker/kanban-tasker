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
    [InlineData("query")]
    [InlineData("aba")]
    [InlineData("owner")]
    [InlineData("cancel")]
    public void QueuedSavedMoveRecoveryCannotRefreshReplacementOwnership(string replacement) => RunBoardUiTest(async () =>
    {
        var post = new TaskCompletionSource<MoveTaskResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var catalogs = 0;
        var writes = 0;
        string? moveId = null;
        var ownerCurrent = true;
        var model = PagedBoardModel(_ =>
        {
            writes++;
            moveId = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]).ClientMoveId;
            return post.Task;
        }, isOwnerCurrent: () => ownerCurrent, columnRead: _ =>
        {
            catalogs++;
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 1000)], null, "v1", 1));
        }, taskRead: _ =>
        {
            var page = Assert.IsType<PageRequest>(TestProxy.CurrentArguments![2]);
            return page.Cursor is null
                ? Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Open")], "expired-owned", "v1", 1000))
                : Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException(HttpStatusCode.BadRequest, "Expired", "paging_cursor_invalid"));
        });
        await model.InitializeAsync();
        var moving = model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Open", TargetColumn = "Open" });
        await model.BoardColumns[0].LoadMoreCommand!.ExecuteAsync(true);
        Assert.Equal(1, catalogs); // Recovery is waiting behind the dispatched write.
        if (replacement == "owner") ownerCurrent = false;
        else if (replacement == "cancel") model.CancelPendingCardQuery();
        else
        {
            model.SearchQuery = "replacement";
            await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
            if (replacement == "aba")
            {
                model.SearchQuery = string.Empty;
                await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
            }
        }
        // SearchQuery also owns a debounced refresh; settle it before attributing reads to queued recovery.
        var queryField = typeof(KanbanTasker.Presentation.ViewModels.BoardViewModel).GetField("_cardQueryCts",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var debounceDeadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (model.IsFilteringCards || queryField.GetValue(model) is not null)
        {
            Assert.True(DateTimeOffset.UtcNow < debounceDeadline, "Replacement query debounce did not settle.");
            await Task.Delay(1);
        }
        Assert.False(moving.IsCompleted);
        var replacementCatalogs = catalogs;
        post.SetResult(new() { Task = new() { Id = 77, BoardId = 7, Category = "Open" }, ClientMoveId = moveId! });
        await moving;
        await WaitForAutomaticBoardRecoveryAsync(model);
        model.CancelPendingCardQuery();
        await Task.Delay(25);
        Assert.Equal(replacementCatalogs, catalogs);
        Assert.Equal(1, writes);
        Assert.Empty(model.LoadErrorMessage);
    });

    [Theory]
    [InlineData(403)]
    [InlineData(429)]
    public void QueuedMoveAfterFailedSerializedRecoveryDoesNotReplayWrite(int status) => RunBoardUiTest(async () =>
    {
        var freshCatalog = new TaskCompletionSource<PageDto<BoardColumnSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var revision = 1;
        var catalogs = 0;
        var writes = 0;
        var model = PagedBoardModel(_ =>
        {
            writes++;
            revision++;
            return Task.FromResult(new MoveTaskResultDto { Task = new() { Id = 77, BoardId = 7, Category = "Open" },
                ClientMoveId = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]).ClientMoveId });
        }, columnRead: _ =>
        {
            catalogs++;
            if (catalogs > 1) { started.TrySetResult(); return freshCatalog.Task; }
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 1000)], null, "v1", 1));
        }, taskRead: _ =>
        {
            var request = Assert.IsType<PageRequest>(TestProxy.CurrentArguments![2]);
            return request.Cursor is null
                ? Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Open")], "v1:1", $"v{revision}", 1000))
                : Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException(HttpStatusCode.Conflict, "Changed", "paging_collection_changed"));
        });
        await model.InitializeAsync();
        var request = new KanbanCardMoveRequest { TaskId = 77, SourceColumn = "Open", TargetColumn = "Open" };
        Assert.True(await model.PersistCustomCardMoveAsync(request));
        await model.BoardColumns[0].LoadMoreCommand!.ExecuteAsync(true);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var queuedMove = model.PersistCustomCardMoveAsync(request);
        Assert.False(queuedMove.IsCompleted);
        Assert.Equal(1, writes);
        freshCatalog.SetException(new KanbanApiException((HttpStatusCode)status, "Read failed", status == 429 ? "rate_limited" : "forbidden",
            retryAfter: status == 429 ? TimeSpan.FromSeconds(125) : null));
        Assert.False(await queuedMove);
        await WaitForAutomaticBoardRecoveryAsync(model);
        Assert.Equal(1, writes);
        Assert.Equal(2, catalogs);
        if (status == 403) Assert.Empty(model.BoardColumns);
        else
        {
            Assert.True(model.HasBoardCooldownNotice);
            Assert.Single(Assert.Single(model.BoardColumns).Cards);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SavedMoveContinuationRecoveryKeepsPrefixWhenAnotherMoveArrives(bool moveDuringRecovery) => RunBoardUiTest(async () =>
    {
        var rows = Enumerable.Range(1, 1000).Select(id => MoveSummary("Open") with { Id = id }).ToList();
        var revision = 1;
        var writes = 0;
        var catalogs = 0;
        var rejectedCursors = new List<string>();
        var stageStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var heldStage = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        PageDto<TaskSummaryDto>? capturedStage = null;
        var model = PagedBoardModel(_ =>
        {
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            Assert.Equal($"v{revision}", request.CollectionVersion);
            writes++;
            var row = rows.Single(value => value.Id == 77);
            rows.Remove(row);
            rows.Insert(rows.FindIndex(value => value.Id == request.BeforeTaskId), row);
            revision++;
            return Task.FromResult(new MoveTaskResultDto
            {
                Task = new TaskDto { Id = 77, BoardId = 7, Category = "Open" }, ClientMoveId = request.ClientMoveId
            });
        }, columnRead: _ =>
        {
            catalogs++;
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", rows.Count)], null, $"v{revision}", 1));
        }, taskRead: _ =>
        {
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
            var request = Assert.IsType<PageRequest>(TestProxy.CurrentArguments[2]);
            Assert.Null(query.AnchorTaskId);
            var offset = request.Cursor is null ? 0 : int.Parse(request.Cursor.Split(':')[1]);
            if (request.Cursor is { } cursor && cursor.Split(':')[0] != $"v{revision}")
            {
                rejectedCursors.Add(cursor);
                return Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException(HttpStatusCode.Conflict,
                    "The board changed", "paging_collection_changed"));
            }
            if (query.AnchorTaskId is { } anchor) offset = rows.FindIndex(row => row.Id == anchor);
            var page = new PageDto<TaskSummaryDto>(rows.Skip(offset).Take(request.PageSize).ToArray(),
                $"v{revision}:{offset + request.PageSize}", $"v{revision}", rows.Count);
            if (revision == 2 && request.Cursor is null && request.PageSize == 50)
            {
                capturedStage = page;
                stageStarted.TrySetResult();
                if (moveDuringRecovery) return heldStage.Task;
            }
            return Task.FromResult(page);
        });
        await model.InitializeAsync();
        var column = Assert.Single(model.BoardColumns);
        while (column.Cards.Count < 300) await column.LoadMoreCommand!.ExecuteAsync(true);
        column.ViewportTaskId = 267;
        column.ViewportTaskOffset = 9;
        var draft = model.CurrentTask;
        draft.Title = "Retained unsaved draft";

        Assert.True(await model.PersistCustomCardMoveAsync(Move(78, 79)));
        await column.LoadMoreCommand!.ExecuteAsync(true);
        await stageStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (moveDuringRecovery)
        {
            var queuedMove = model.PersistCustomCardMoveAsync(Move(79, 80));
            Assert.False(queuedMove.IsCompleted);
            Assert.Equal(1, writes);
            heldStage.SetResult(capturedStage!);
            Assert.True(await queuedMove);
        }
        await WaitForAutomaticBoardRecoveryAsync(model);
        if (!moveDuringRecovery)
        {
            // A later genuine input should get its own bounded recovery after coherent success.
            Assert.True(await model.PersistCustomCardMoveAsync(Move(79, 80)));
            await column.LoadMoreCommand!.ExecuteAsync(true);
            await WaitForAutomaticBoardRecoveryAsync(model);
        }
        else
        {
            await column.LoadMoreCommand!.ExecuteAsync(true);
            await WaitForAutomaticBoardRecoveryAsync(model);
        }
        Assert.Equal(2, writes);
        Assert.Same(column, Assert.Single(model.BoardColumns));
        Assert.Equal(267, column.ViewportTaskId);
        Assert.Equal(9, column.ViewportTaskOffset);
        Assert.Same(draft, model.CurrentTask);
        Assert.Equal("Retained unsaved draft", draft.Title);
        Assert.True(column.Cards.Count >= 300);
        Assert.Equal(1, column.Cards.Count(card => card.Id == "77"));
        Assert.False(column.HasPagingError,
            $"A saved move invalidated recovery: {column.PagingError}; catalogs={catalogs}; rejected={string.Join(",", rejectedCursors)}");
        Assert.Equal($"v{revision}", Assert.Single(model.BoardTaskPages.Columns).Tasks.CollectionVersion);

        static KanbanCardMoveRequest Move(int after, int before) => new()
        {
            TaskId = 77, SourceColumn = "Open", TargetColumn = "Open", NewIndex = after - 1,
            AfterTaskId = after, BeforeTaskId = before
        };
    });
}
