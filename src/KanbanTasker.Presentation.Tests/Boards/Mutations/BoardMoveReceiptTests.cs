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
    [Fact]
    public async Task RejectedNeighborPairRestoresCardAndRefreshAllowsOneNewMove()
    {
        var writes = 0;
        var model = PagedBoardModel(_ =>
        {
            writes++;
            if (writes == 1)
                return Task.FromException<MoveTaskResultDto>(new KanbanApiException(HttpStatusCode.Conflict,
                    "Move neighbors are no longer adjacent in the target board column. Refresh and try again.", "task_move_conflict"));
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            return Task.FromResult(new MoveTaskResultDto
            {
                Task = new() { Id = 77, BoardId = 7, Category = request.Category },
                ClientMoveId = request.ClientMoveId
            });
        }, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
            [MoveColumn(1, "Open", 1), MoveColumn(2, "Done", 0)], null, "v1", 2)),
            taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>(
                Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]).ColumnGroup == "OPEN"
                    ? [MoveSummary("Open")] : [], null, "v1", 1)));
        await model.InitializeAsync();
        var move = new KanbanCardMoveRequest { TaskId = 77, SourceColumn = "Open", TargetColumn = "Done" };
        Assert.False(await model.PersistCustomCardMoveAsync(move));
        Assert.Contains("no longer adjacent", model.LoadErrorMessage);
        Assert.Equal("Open", model.BoardColumns.Single(column => column.Cards.Any(card => card.Id == "77")).Name);
        Assert.Equal(1, model.BoardColumns.Sum(column => column.Cards.Count(card => card.Id == "77")));
        Assert.Equal(1, writes);
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.Equal(1, writes);
        Assert.True(await model.PersistCustomCardMoveAsync(move));
        Assert.Equal(2, writes);
        Assert.Empty(model.LoadErrorMessage);
        Assert.Equal("Done", model.BoardColumns.Single(column => column.Cards.Any(card => card.Id == "77")).Name);
    }

    [Fact]
    public async Task PickerCannotDispatchWhenFreshOwnedReadNoLongerRetainsSource()
    {
        var sourcePresent = true;
        var writes = 0;
        var model = PagedBoardModel(method => method.Name switch
        {
            nameof(IClientBoardDestinationSession.ReadMoveColumnsAsync) => Task.FromResult(new PageDto<ConfiguredColumnDto>([new(2, 7, "Done", 2)], null, "v1", 1)),
            nameof(IClientBoardTaskSession.MoveOwnedTaskAsync) => UnexpectedWrite(),
            _ => throw new InvalidOperationException(method.Name)
        }, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", sourcePresent ? 1 : 0), MoveColumn(2, "Done", 0)], null, "v1", 2)),
            taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>(sourcePresent && Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]).ColumnGroup == "OPEN"
                ? [MoveSummary("Open")] : [], null, "v1", sourcePresent ? 1 : 0)));
        Task<MoveTaskResultDto> UnexpectedWrite() { writes++; return Task.FromResult(new MoveTaskResultDto()); }
        await model.InitializeAsync();
        using var picker = model.OpenDestinationPicker(false)!;
        await picker.SearchAsync("Done");
        sourcePresent = false;
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.DoesNotContain(model.Board.Tasks, task => task.ID == 77);
        await model.ApplyDestinationAsync(picker, Assert.Single(picker.Results.Items), 77, false);
        Assert.Equal(0, writes);
        Assert.Contains("source card is no longer retained", model.LoadErrorMessage);
    }

    [Fact]
    public async Task MenuCannotTreatSelfOnlyIncompleteProofAsEmptyDestination()
    {
        var writes = 0;
        var proofs = 0;
        var model = PagedBoardModel(_ => { writes++; return Task.FromResult(new MoveTaskResultDto()); },
            taskRead: _ =>
            {
                var page = Assert.IsType<PageRequest>(TestProxy.CurrentArguments![2]);
                if (page.PageSize == 3) proofs++;
                return Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Open")], page.PageSize == 3 ? "unread-neighbor" : null, "v1", 2));
            });
        await model.InitializeAsync();
        model.MoveTaskToTop(77);
        Assert.Equal(1, proofs);
        Assert.Equal(0, writes);
        Assert.Contains("destination start is not complete", model.LoadErrorMessage);
    }

    [Theory]
    [InlineData(125)]
    [InlineData(0)]
    public async Task RejectedPostCooldownBlocksNewProofAndWriteUntilDeadlineAndVerifiedSuccessClearsMoveError(int seconds)
    {
        var writes = 0;
        var proofs = 0;
        var model = PagedBoardModel(_ =>
        {
            writes++;
            if (writes == 1) return Task.FromException<MoveTaskResultDto>(new KanbanApiException(HttpStatusCode.TooManyRequests, "Wait", "rate_limited", retryAfter: TimeSpan.FromSeconds(seconds)));
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            return Task.FromResult(new MoveTaskResultDto { Task = new() { Id = 77, BoardId = 7, Category = request.Category }, ClientMoveId = request.ClientMoveId });
        }, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 1), MoveColumn(2, "Done", 0)], null, "v1", 2)),
            taskRead: _ =>
            {
                if (Assert.IsType<PageRequest>(TestProxy.CurrentArguments![2]).PageSize == 3) proofs++;
                return Task.FromResult(new PageDto<TaskSummaryDto>(Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments[1]).ColumnGroup == "OPEN" ? [MoveSummary("Open")] : [], null, "v1", 1));
            });
        await model.InitializeAsync();
        var move = new KanbanCardMoveRequest { TaskId = 77, SourceColumn = "Open", TargetColumn = "Done" };
        Assert.False(await model.PersistCustomCardMoveAsync(move));
        Assert.Contains("Card move could not be saved.", model.LoadErrorMessage);
        Assert.False(await model.PersistCustomCardMoveAsync(move)); // Ordinary drag stays disabled while feedback needs attention.
        model.MoveTaskToTop(77); // The shared context path independently enforces the same deadline.
        Assert.Equal(seconds == 0 ? 2 : 1, writes);
        Assert.Equal(seconds == 0 ? 1 : 0, proofs);
        if (seconds == 0) Assert.Empty(model.LoadErrorMessage);
        else Assert.Equal("Open", model.BoardColumns.Single(column => column.Cards.Any(card => card.Id == "77")).Name);
    }

    [Fact]
    public async Task RepeatedAcknowledgedMovesDoNotReloadUnrelatedOwnedHistoryOrTagCapabilities()
    {
        var names = new[] { "Open", "Done", "Review", "Closed", "Backlog" };
        var rows = names.ToDictionary(name => name, name => Enumerable.Range(1, 250)
            .Select(index => MoveSummary(name) with { Id = (Array.IndexOf(names, name) + 1) * 1000 + index }).ToList());
        rows["Open"].Insert(1, MoveSummary("Open"));
        var revision = 1;
        var taskReads = 0;
        var proofs = 0;
        var catalogs = 0;
        var tags = 0;
        var writes = 0;
        var model = PagedBoardModel(method =>
        {
            Assert.Equal(nameof(IClientBoardTaskSession.MoveOwnedTaskAsync), method.Name);
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            Assert.Equal($"v{revision}", request.CollectionVersion);
            writes++;
            var moved = rows.Values.SelectMany(value => value).Single(row => row.Id == 77);
            foreach (var value in rows.Values) value.RemoveAll(row => row.Id == 77);
            var target = rows[request.Category];
            var position = request.BeforeTaskId is { } before ? target.FindIndex(row => row.Id == before) : target.Count;
            target.Insert(position, moved with { Category = request.Category });
            revision++;
            return Task.FromResult(new MoveTaskResultDto
            {
                Task = new TaskDto { Id = 77, BoardId = 7, Category = request.Category, PositionKey = 1500 },
                ClientMoveId = request.ClientMoveId
            });
        }, columnRead: _ =>
        {
            catalogs++;
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>(names.Select((name, index) => MoveColumn(index + 1, name, rows[name].Count)).ToArray(),
                null, $"v{revision}", 5));
        }, taskRead: _ =>
        {
            taskReads++;
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
            var page = Assert.IsType<PageRequest>(TestProxy.CurrentArguments[2]);
            var source = rows[names.Single(name => name.ToUpperInvariant() == query.ColumnGroup)];
            var offset = page.Cursor is null ? 0 : int.Parse(page.Cursor.Split(':')[1]);
            if (query.AnchorTaskId is { } anchor) offset = source.FindIndex(row => row.Id == anchor);
            if (page.PageSize == 3) proofs++;
            var items = source.Skip(offset).Take(page.PageSize).ToArray();
            return Task.FromResult(new PageDto<TaskSummaryDto>(items, offset + items.Length < source.Count ? $"v{revision}:{offset + items.Length}" : null,
                $"v{revision}", source.Count, IsAnchoredWindow: query.AnchorTaskId is not null));
        }, tagRead: _ => { tags++; throw new InvalidOperationException("Empty tag names must not discover capabilities."); });
        await model.InitializeAsync();
        foreach (var column in model.BoardColumns.Skip(3)) await column.LoadMoreCommand!.ExecuteAsync(null);
        var backlog = model.BoardColumns.Single(column => column.Name == "Backlog");
        while (backlog.Cards.Count < 150) await backlog.LoadMoreCommand!.ExecuteAsync(null);
        backlog.ViewportTaskId = 5114;
        backlog.ViewportTaskOffset = 7;
        var baseline = taskReads;
        var draft = model.CurrentTask;
        draft.Title = "Unsaved editor";
        for (var move = 0; move < 8; move++)
        {
            var source = model.BoardColumns.Single(column => column.Cards.Any(card => card.Id == "77"));
            var target = model.BoardColumns.Single(column => column.Name == names[(move + 1) % 5]);
            var neighbors = target.Cards.Where(card => card.Id != "77").Take(2).ToArray();
            var card = source.Cards.Single(value => value.Id == "77");
            source.Cards.Remove(card);
            target.Cards.Insert(1, card);
            var accepted = await model.PersistCustomCardMoveAsync(new KanbanCardMoveRequest
            {
                TaskId = 77, SourceColumn = source.Name, TargetColumn = target.Name, NewIndex = 1,
                AfterTaskId = int.Parse(neighbors[0].Id), BeforeTaskId = int.Parse(neighbors[1].Id)
            });
            Assert.True(accepted, $"Move {move}: {model.LoadErrorMessage}");
            Assert.Equal(1, model.BoardColumns.Sum(column => column.Cards.Count(value => value.Id == "77")));
            Assert.All(model.BoardColumns, column => Assert.Equal(rows[column.Name].Count, column.TotalCount));
        }
        Assert.Equal(8, writes);
        Assert.Equal(7, proofs);
        Assert.Equal(baseline + 7, taskReads);
        Assert.Equal(1, catalogs);
        Assert.Equal(0, tags);
        Assert.Equal("v1", model.BoardTaskPages.Catalog.CollectionVersion);
        Assert.All(model.BoardTaskPages.Columns, column => Assert.Equal("v1", column.Tasks.CollectionVersion));
        Assert.Equal(5114, backlog.ViewportTaskId);
        Assert.Equal(7, backlog.ViewportTaskOffset);
        Assert.True(backlog.Cards.Count >= 150);
        Assert.Same(draft, model.CurrentTask);
        Assert.Equal("Unsaved editor", draft.Title);
        Assert.Empty(model.LoadErrorMessage);
    }

    [Fact]
    public async Task MenuMoveAfterReceiptUsesDisplayedCategoryAndOneUnfilteredCurrentProof()
    {
        var writes = 0;
        var proofs = 0;
        var model = PagedBoardModel(_ =>
        {
            writes++;
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            Assert.Equal("Done", request.Category);
            Assert.Equal(writes == 1 ? "v1" : "v2", request.CollectionVersion);
            return Task.FromResult(new MoveTaskResultDto { Task = new() { Id = 77, BoardId = 7, Category = "Done" }, ClientMoveId = request.ClientMoveId });
        }, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 1), MoveColumn(2, "Done", 1)], null, "v1", 2)),
            taskRead: _ =>
            {
                var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
                var page = Assert.IsType<PageRequest>(TestProxy.CurrentArguments[2]);
                if (page.PageSize == 3)
                {
                    proofs++;
                    Assert.Empty(query.Query);
                    Assert.Equal("manual", query.Sort);
                    Assert.Equal("active", query.Archive);
                    return Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Done") with { Id = 88 }], null, "v2", 2));
                }
                return Task.FromResult(new PageDto<TaskSummaryDto>(query.ColumnGroup == "OPEN" ? [MoveSummary("Open")] : [MoveSummary("Done") with { Id = 88 }], null, "v1", 1));
            });
        await model.InitializeAsync();
        Assert.True(await model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Open", TargetColumn = "Done", AfterTaskId = 88 }));
        Assert.Equal("Done", model.Board.Tasks.Single(task => task.ID == 77).Category);
        model.MoveTaskToTop(77);
        Assert.Equal(2, writes);
        Assert.Equal(1, proofs);
        Assert.Equal("77", model.BoardColumns.Single(column => column.Name == "Done").Cards[0].Id);
        Assert.Empty(model.LoadErrorMessage);
    }

    [Fact]
    public async Task ReorderedMixedCaseTagNamesDoNotRediscoverUnchangedMetadata()
    {
        var reads = 0;
        var model = PagedBoardModel(_ =>
        {
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            return Task.FromResult(new MoveTaskResultDto { Task = new() { Id = 77, BoardId = 7, Category = "Done" }, ClientMoveId = request.ClientMoveId });
        }, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 2), MoveColumn(2, "Done", 0)], null, "v1", 2)),
            taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>(Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]).ColumnGroup == "OPEN"
                ? [MoveSummary("Open") with { Tags = "Foo" }, MoveSummary("Open") with { Id = 88, Tags = "foo" }] : [], null, "v1", 2)),
            tagRead: _ => { reads++; return Task.FromResult<IReadOnlyList<TaskTagDto>>([new() { Id = 1, WorkspaceId = 11, Name = "Foo" }]); });
        await model.InitializeAsync();
        Assert.Equal(1, reads);
        Assert.True(await model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Open", TargetColumn = "Done" }));
        Assert.Equal(1, reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnchangedTagNamesDoNotReloadOnPageRevisionButExplicitRefreshObservesRecolor(bool initiallyFails)
    {
        var reads = 0;
        var revision = 1;
        var model = PagedBoardModel(columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 1)], null, $"v{revision}", 1)),
            taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Open") with { Tags = "Far" }], null, $"v{revision}", 1)),
            tagRead: _ =>
            {
                reads++;
                return initiallyFails && reads == 1
                    ? Task.FromException<IReadOnlyList<TaskTagDto>>(new KanbanApiException(HttpStatusCode.TooManyRequests, "Wait", "rate_limited", retryAfter: TimeSpan.Zero))
                    : Task.FromResult<IReadOnlyList<TaskTagDto>>([new() { Id = 1, WorkspaceId = 11, Name = "Far", ColorHex = reads == 1 ? "#123456" : "#654321" }]);
            });
        await model.InitializeAsync();
        Assert.Equal(1, reads);
        await model.LoadMoreBoardColumnsCommand.ExecuteAsync(null);
        Assert.Equal(1, reads);
        revision++;
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.Equal(2, reads);
        Assert.Equal("#654321", Assert.Single(model.BoardColumns[0].Cards[0].TagChips).ColorHex);
        Assert.Empty(model.LoadErrorMessage);
    }

    [Theory]
    [InlineData("wrong-receipt")]
    [InlineData("wrong-task")]
    [InlineData("wrong-destination")]
    public async Task InvalidAcknowledgedReceiptHoldsPlacementAndRequiresReadOnlyRecoveryBeforeMoreWrites(string defect)
    {
        var writes = 0;
        var model = PagedBoardModel(_ =>
        {
            writes++;
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            return Task.FromResult(new MoveTaskResultDto
            {
                Task = new() { Id = defect == "wrong-task" ? 88 : 77, BoardId = 7, Category = defect == "wrong-destination" ? "Open" : "Done" },
                ClientMoveId = defect == "wrong-receipt" ? "other-attempt" : request.ClientMoveId
            });
        }, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 1), MoveColumn(2, "Done", 0)], null, "v1", 2)),
            taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>(Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]).ColumnGroup == "OPEN"
                ? [MoveSummary("Open")] : [], null, "v1", 1)));
        await model.InitializeAsync();
        Assert.True(await model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Open", TargetColumn = "Done" }));
        Assert.True(model.HasPendingCardMove(77));
        Assert.Contains("receipt could not be verified", model.LoadErrorMessage);
        Assert.False(await model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Done", TargetColumn = "Open" }));
        Assert.Equal(1, writes);
        Assert.Equal("Done", model.BoardColumns.Single(column => column.Cards.Any(card => card.Id == "77")).Name);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(200)]
    public async Task StaleDestinationProofNeverReplaysSavedWriteAndRejectsChangedNeighbors(int status)
    {
        var writes = 0;
        var proofReads = 0;
        var model = PagedBoardModel(_ =>
        {
            writes++;
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            return Task.FromResult(new MoveTaskResultDto { Task = new TaskDto { Id = 77, BoardId = 7, Category = "Done" }, ClientMoveId = request.ClientMoveId });
        }, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", 1), MoveColumn(2, "Done", 1)], null, "v1", 2)),
        taskRead: _ =>
        {
            var page = Assert.IsType<PageRequest>(TestProxy.CurrentArguments![2]);
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments[1]);
            if (page.PageSize == 3)
            {
                proofReads++;
                return status == 200
                    ? Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Open") with { Id = 999 }], null, "v2", 1))
                    : Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException((HttpStatusCode)status, "Rejected", "rejected", retryAfter: TimeSpan.FromSeconds(125)));
            }
            return Task.FromResult(new PageDto<TaskSummaryDto>(query.ColumnGroup == "OPEN" ? [MoveSummary("Open")] : [MoveSummary("Done") with { Id = 88 }], null, "v1", 1));
        });
        await model.InitializeAsync();
        Assert.True(await model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Open", TargetColumn = "Done", BeforeTaskId = 88 }));
        Assert.False(await model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Done", TargetColumn = "Open", BeforeTaskId = 99 }));
        Assert.Equal(1, writes);
        Assert.Equal(1, proofReads);
        if (status == 403)
        {
            Assert.Empty(model.BoardColumns);
            Assert.Empty(model.TaskDetails);
        }
        else
        {
            Assert.Equal("Done", model.BoardColumns.Single(column => column.Cards.Any(card => card.Id == "77")).Name);
            Assert.False(await model.PersistCustomCardMoveAsync(new() { TaskId = 77, SourceColumn = "Done", TargetColumn = "Open", BeforeTaskId = 99 }));
            Assert.Equal(1, writes);
            if (status == 429) Assert.Equal(1, proofReads);
        }
    }
}
