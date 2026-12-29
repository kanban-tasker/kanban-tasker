using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void QueryReplacementResetsEveryReusedColumnWhileRefreshKeepsBookmarks(bool replaceQuery) => RunBoardUiTest(async () =>
    {
        var filtered = false;
        var model = PagedBoardModel(effective: true, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
            [MoveColumn(1, "Open", filtered ? 1 : 50) with { GroupKey = "", FirstConfiguredColumnId = 1 },
             MoveColumn(2, "Closed", filtered ? 0 : 50) with { GroupKey = "", FirstConfiguredColumnId = 1 }],
            null, "v1", 2)), taskRead: _ =>
        {
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
            var column = query.EffectiveColumnId!.Value;
            var rows = filtered
                ? column == 1 ? new[] { MoveSummary("Open") with { Id = 1005 } } : []
                : Enumerable.Range(column * 1000 + 1, 50)
                    .Select(id => MoveSummary(column == 1 ? "Open" : "Closed") with { Id = id }).ToArray();
            return Task.FromResult(new PageDto<TaskSummaryDto>(rows, null, "v1", rows.Length));
        });
        await model.InitializeAsync();
        var columns = model.BoardColumns.ToArray();
        Assert.Equal(2, columns.Length);
        foreach (var column in columns)
        {
            column.SetTaskReadAdmission(true);
            column.ViewportTaskId = column.Id * 1000 + 42;
            column.ViewportTaskOffset = 7;
            column.IsViewportRestorePending = false;
        }
        var versions = columns.Select(column => column.ViewportRestoreVersion).ToArray();
        var restoreAnchors = columns.Select(_ => new List<int?>()).ToArray();
        for (var index = 0; index < columns.Length; index++)
        {
            var column = columns[index];
            var anchors = restoreAnchors[index];
            column.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(KanbanBoardColumn.ViewportRestoreVersion))
                    anchors.Add(column.ViewportTaskId);
            };
        }
        if (replaceQuery)
        {
            filtered = true;
            model.SearchQuery = "Open - 005";
            model.CancelPendingCardQuery();
            await Task.Yield();
        }
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        for (var index = 0; index < columns.Length; index++)
        {
            var column = columns[index];
            Assert.Same(column, model.BoardColumns[index]);
            if (replaceQuery)
            {
                Assert.Null(column.ViewportTaskId);
                Assert.Equal(0, column.ViewportTaskOffset);
                Assert.True(column.ViewportRestoreVersion > versions[index]);
                Assert.Contains(null, restoreAnchors[index]);
                Assert.True(column.IsViewportRestorePending);
            }
            else
            {
                Assert.Equal(column.Id * 1000 + 42, column.ViewportTaskId);
                Assert.Equal(7, column.ViewportTaskOffset);
            }
        }
        Assert.Equal(replaceQuery ? 1 : 50, columns[0].Cards.Count);
        Assert.Equal(replaceQuery ? 0 : 50, columns[1].Cards.Count);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FilteredEditorMovePublishesLaterColumnOnlyWhenViewportReadIsAdmitted(bool readmitClosed) => RunBoardUiTest(async () =>
    {
        var filtered = false;
        var moved = false;
        var taskReads = new List<int>();
        var model = PagedBoardModel(effective: true, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
            Enumerable.Range(1, 5).Select(id => MoveColumn(id, id == 1 ? "Open" : id == 5 ? "Closed" : $"Column{id}",
                filtered ? id == (moved ? 5 : 1) ? 1 : 0 : 50) with
                { GroupKey = "", FirstConfiguredColumnId = 1 }).ToArray(), null, moved ? "v2" : "v1", 5)),
            taskRead: _ =>
            {
                var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
                var columnId = query.EffectiveColumnId!.Value;
                taskReads.Add(columnId);
                var category = columnId == 1 ? "Open" : columnId == 5 ? "Closed" : $"Column{columnId}";
                var rows = filtered
                    ? columnId == (moved ? 5 : 1) ? new[] { MoveSummary(category) with { Id = 1005 } } : []
                    : Enumerable.Range(columnId * 1000 + 1, 50).Select(id => MoveSummary(category) with { Id = id }).ToArray();
                return Task.FromResult(new PageDto<TaskSummaryDto>(rows, null, moved ? "v2" : "v1", rows.Length));
            }, mutation: method =>
            {
                Assert.Equal(nameof(KanbanTasker.Presentation.Services.IClientBoardTaskSession.SaveOwnedTaskAsync), method.Name);
                var request = Assert.IsType<TaskDto>(TestProxy.CurrentArguments![1]);
                Assert.Equal("Closed", request.Category);
                moved = true;
                return Task.FromResult(request);
            });
        await model.InitializeAsync();
        var closed = model.BoardColumns.Single(column => column.Id == 5);
        foreach (var column in model.BoardColumns) column.SetTaskReadAdmission(true);
        await closed.LoadMoreCommand!.ExecuteAsync(null);
        closed.ViewportTaskId = 5042;
        closed.ViewportTaskOffset = 7;
        filtered = true;
        model.SearchQuery = "Open - 005";
        model.CancelPendingCardQuery();
        await Task.Yield();
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.Same(closed, model.BoardColumns.Single(column => column.Id == 5));
        Assert.Equal(0, closed.TotalCount);
        Assert.Empty(closed.Cards);
        Assert.False(closed.IsTaskReadAdmitted);
        if (readmitClosed)
        {
            // Model the native board's measured admission and each column's
            // LoadInitialPage reaction, including the authorized empty window.
            foreach (var column in model.BoardColumns)
            {
                column.SetTaskReadAdmission(true);
                if (column.Cards.Count == 0 && column.LoadMoreCommand!.CanExecute(null))
                    await column.LoadMoreCommand.ExecuteAsync(null);
            }
            Assert.True(closed.IsTaskWindowCurrent);
            Assert.Empty(closed.Cards);
        }
        await model.EditTaskAsync(1005);
        model.CurrentTask.Category = "Closed";
        taskReads.Clear();
        await model.SaveTaskAsync();
        Assert.True(moved);
        Assert.Empty(model.TaskSaveErrorMessage);
        Assert.Equal(1, closed.TotalCount);
        if (readmitClosed)
        {
            Assert.Equal("1005", Assert.Single(closed.Cards).Id);
            Assert.Contains(5, taskReads);
        }
        else
        {
            Assert.Empty(closed.Cards);
            Assert.DoesNotContain(5, taskReads);
        }
    });

    [Theory]
    [InlineData(400)]
    [InlineData(409)]
    public void AutomaticRecoveryReadsOneVisiblePageAndKeepsThousandRowsReversible(int status) => RunBoardUiTest(async () =>
    {
        var scenario = new AutomaticRecoveryScenario(status);
        await scenario.InitializeAsync();
        var column = scenario.Column;
        var original = column.Cards.Single(card => card.Id == "250");
        await scenario.FailContinuationAsync();
        await WaitForAutomaticBoardRecoveryAsync(scenario.Model);
        Assert.Single(scenario.FreshReads);
        Assert.Equal(242, scenario.FreshReads[0].AnchorTaskId);
        Assert.Equal(50, column.Cards.Count);
        Assert.Equal(1000, column.TotalCount);
        Assert.Equal(250, column.ViewportTaskId);
        Assert.Equal(7, column.ViewportTaskOffset);
        Assert.Same(original, column.Cards.Single(card => card.Id == "250"));
        Assert.True(column.IsViewportRestorePending);
        scenario.Model.BoardTaskPages.VerifyReadOrWriteCooldown();
        var window = scenario.Model.BoardTaskPages.Columns[0].Tasks;
        Assert.True(window.HasEarlierResults);
        for (var step = 0; window.CanLoadPrevious && step < 30; step++)
        {
            column.ViewportTaskId = window.Items[0].Id;
            await column.LoadPreviousCommand!.ExecuteAsync(null);
            Assert.InRange(window.Items.Count, 1, 300);
            Assert.False(window.HasError);
        }
        Assert.False(window.HasEarlierResults);
        Assert.Equal(1, window.Items[0].Id);
        for (var step = 0; window.CanLoadMore && step < 30; step++)
        {
            column.ViewportTaskId = window.Items[^10].Id;
            await column.LoadMoreCommand!.ExecuteAsync(null);
            Assert.InRange(window.Items.Count, 1, 300);
            Assert.False(window.HasError);
        }
        Assert.False(window.HasMore);
        Assert.Equal(1000, window.Items[^1].Id);
    });

    [Fact]
    public void CompletedCenteredRecoveryDoesNotDisqualifyLaterReceiptProofWithoutOwnerReset() => RunBoardUiTest(async () =>
    {
        var scenario = new AutomaticRecoveryScenario();
        await scenario.InitializeAsync();
        await scenario.FailContinuationAsync();
        await WaitForAutomaticBoardRecoveryAsync(scenario.Model);
        Assert.Single(scenario.FreshReads);
        Assert.Equal(50, scenario.Column.Cards.Count);
        var ownershipVersion = scenario.Model.BoardTaskPages.OwnershipVersion;

        Assert.True(await scenario.Model.PersistCustomCardMoveAsync(RecoveryMove()));
        Assert.True(scenario.Model.HasPendingCardMove(250));
        scenario.Version = 3;
        await scenario.Model.BoardTaskPages.RefreshAsync();
        await scenario.Model.BoardTaskPages.Columns[0].Tasks.LoadMoreAsync();

        Assert.Equal(ownershipVersion, scenario.Model.BoardTaskPages.OwnershipVersion);
        Assert.Equal("v3", scenario.Model.BoardTaskPages.Columns[0].Tasks.CollectionVersion);
        Assert.False(scenario.Model.HasPendingCardMove(250));
        Assert.Equal(1, scenario.Writes);
        Assert.Equal(250, scenario.Column.ViewportTaskId);
        Assert.Equal(7, scenario.Column.ViewportTaskOffset);
        scenario.Model.BoardTaskPages.VerifyReadOrWriteCooldown();
    });

    [Fact]
    public void HeldAutomaticRecoveryCoalescesLatestUpwardViewportAndEditorPinOnce() => RunBoardUiTest(async () =>
    {
        var scenario = new AutomaticRecoveryScenario();
        var held = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.FreshRead = (query, request) =>
        {
            if (scenario.FreshReads.Count != 1) return null;
            started.TrySetResult();
            return held.Task;
        };
        await scenario.InitializeAsync();
        await scenario.FailContinuationAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var column = scenario.Column;
        column.ViewportTaskId = 210;
        column.ViewportTaskId = 190;
        column.ViewportTaskOffset = 11;
        await scenario.Model.EditTaskAsync(175);
        held.SetResult(scenario.Page(new() { AnchorTaskId = 242 }, new() { PageSize = 50 }));
        await WaitForAutomaticBoardRecoveryAsync(scenario.Model);
        Assert.Equal(2, scenario.FreshReads.Count);
        Assert.Equal(167, scenario.FreshReads[1].AnchorTaskId);
        Assert.Equal(190, column.ViewportTaskId);
        Assert.Equal(11, column.ViewportTaskOffset);
        Assert.Contains(column.Cards, card => card.Id == "175" && card.IsOpenInEditor);
        Assert.Contains(column.Cards, card => card.Id == "190");
        Assert.False(column.HasPagingError);
    });

    [Fact]
    public void InputChangingDuringTheOneReplanCannotPublishMissingViewportOrFanOut() => RunBoardUiTest(async () =>
    {
        var scenario = new AutomaticRecoveryScenario();
        var first = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.FreshRead = (_, _) =>
        {
            if (scenario.FreshReads.Count == 1) { firstStarted.TrySetResult(); return first.Task; }
            secondStarted.TrySetResult();
            return second.Task;
        };
        await scenario.InitializeAsync();
        await scenario.FailContinuationAsync();
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        scenario.Column.ViewportTaskId = 190;
        first.SetResult(scenario.Page(new() { AnchorTaskId = 242 }, new() { PageSize = 50 }));
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        scenario.Column.ViewportTaskId = 110;
        scenario.Column.ViewportTaskOffset = 13;
        second.SetResult(scenario.Page(new() { AnchorTaskId = 182 }, new() { PageSize = 50 }));
        await WaitForAutomaticBoardRecoveryAsync(scenario.Model);
        Assert.Equal(2, scenario.FreshReads.Count);
        Assert.Equal(300, scenario.Column.Cards.Count);
        Assert.Equal(110, scenario.Column.ViewportTaskId);
        Assert.Equal(13, scenario.Column.ViewportTaskOffset);
        Assert.True(scenario.Column.HasPagingError);
        Assert.Throws<InvalidOperationException>(scenario.Model.BoardTaskPages.VerifyReadOrWriteCooldown);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnresolvedRecoveryRejectsQueuedMoveWithoutReplayAndHealthyExplicitRetryResumes(bool missingPin) => RunBoardUiTest(async () =>
    {
        var scenario = new AutomaticRecoveryScenario();
        var held = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.FreshRead = (_, _) => { started.TrySetResult(); return held.Task; };
        await scenario.InitializeAsync();
        if (missingPin) await scenario.Model.EditTaskAsync(240);
        scenario.Model.CurrentTask.Title = "Independent draft";
        await scenario.FailContinuationAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var queued = scenario.Model.PersistCustomCardMoveAsync(RecoveryMove());
        Assert.Equal(0, scenario.Writes);
        if (missingPin)
        {
            scenario.ServerIds = scenario.ServerIds.Where(id => id != 240).ToArray();
            held.SetResult(scenario.Page(new() { AnchorTaskId = 232 }, new() { PageSize = 50 }));
        }
        else held.SetException(new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Unavailable", "service_unavailable"));
        await WaitForAutomaticBoardRecoveryAsync(scenario.Model);
        Assert.False(await queued);
        Assert.Equal(0, scenario.Writes);
        Assert.Equal(300, scenario.Column.Cards.Count);
        Assert.Equal("Independent draft", scenario.Model.CurrentTask.Title);
        Assert.True(scenario.Column.HasPagingError);
        Assert.Throws<InvalidOperationException>(scenario.Model.BoardTaskPages.VerifyReadOrWriteCooldown);
        scenario.FreshRead = null;
        await scenario.Model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        scenario.Model.BoardTaskPages.VerifyReadOrWriteCooldown();
        Assert.True(await scenario.Model.PersistCustomCardMoveAsync(RecoveryMove()));
        await WaitForAutomaticBoardRecoveryAsync(scenario.Model);
        Assert.Equal(1, scenario.Writes);
        Assert.Equal("Independent draft", scenario.Model.CurrentTask.Title);
    });

    [Fact]
    public void ProtectedSpanExpandsOnlyItsRequiredBoundedPages() => RunBoardUiTest(async () =>
    {
        var scenario = new AutomaticRecoveryScenario();
        await scenario.InitializeAsync();
        await scenario.Model.EditTaskAsync(30);
        await scenario.FailRevisionRefreshAsync();
        await WaitForAutomaticBoardRecoveryAsync(scenario.Model);
        Assert.Equal(5, scenario.FreshReads.Count);
        Assert.Equal(22, scenario.FreshReads[0].AnchorTaskId);
        Assert.Equal(250, scenario.Column.Cards.Count);
        Assert.Contains(scenario.Column.Cards, card => card.Id == "30" && card.IsOpenInEditor);
        Assert.Contains(scenario.Column.Cards, card => card.Id == "250");
        Assert.False(scenario.Column.HasPagingError);
    });

    [Theory]
    [InlineData(401)]
    [InlineData(402)]
    [InlineData(403)]
    [InlineData(404)]
    public void RecoveryAnchorAuthorityFailureClearsAllProtectedBoardRows(int status) => RunBoardUiTest(async () =>
    {
        var scenario = new AutomaticRecoveryScenario();
        scenario.FreshRead = (_, _) => Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException(
            (HttpStatusCode)status, "Unavailable position", status == 404 ? "paging_resource_not_found" : "denied"));
        await scenario.InitializeAsync();
        await scenario.FailContinuationAsync();
        await WaitForAutomaticBoardRecoveryAsync(scenario.Model);
        Assert.Empty(scenario.Model.BoardColumns);
        Assert.Empty(scenario.Model.Board.Tasks);
        Assert.Empty(scenario.Model.TaskDetails);
        Assert.False(scenario.Model.IsPaneOpen);
        Assert.Single(scenario.FreshReads);
    });

    [Fact]
    public void LateRecoveryTaskCannotPublishIntoAReplacementOwner() => RunBoardUiTest(async () =>
    {
        var scenario = new AutomaticRecoveryScenario();
        var held = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.FreshRead = (_, _) => { started.TrySetResult(); return held.Task; };
        await scenario.InitializeAsync();
        await scenario.FailContinuationAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var replacement = CreateProxy<ICompleteBoardPages>(method => method.Name switch
        {
            nameof(KanbanTasker.Presentation.Services.IClientBoardTaskSession.SupportsBoardTaskPagesAsync) => Task.FromResult(true),
            nameof(KanbanTasker.Presentation.Services.IClientBoardTaskSession.ReadEditorConfigurationAsync) => Task.FromResult(new KanbanTasker.Presentation.Services.BoardEditorConfiguration([], [])),
            nameof(KanbanTasker.Presentation.Services.IClientBoardTaskPageReader.ReadBoardColumnsPageAsync) => Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(9, "Replacement", 1)], null, "new-owner", 1)),
            nameof(KanbanTasker.Presentation.Services.IClientTaskPageReader.ReadTasksPageAsync) => Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Replacement") with { Id = 999 }], null, "new-owner", 1)),
            _ => throw new InvalidOperationException(method.Name)
        });
        scenario.Model.CancelPagedReads();
        scenario.Model.ConfigureCloudPaging(replacement, 11, new(8, 2), () => true, action => action());
        await scenario.Model.InitializeAsync();
        held.SetResult(scenario.Page(new() { AnchorTaskId = 242 }, new() { PageSize = 50 }));
        await WaitForAutomaticBoardRecoveryAsync(scenario.Model);
        Assert.Equal("Replacement", Assert.Single(scenario.Model.BoardColumns).Name);
        Assert.Equal("999", Assert.Single(scenario.Model.BoardColumns[0].Cards).Id);
        Assert.Equal("new-owner", scenario.Model.BoardTaskPages.Catalog.CollectionVersion);
    });

    [Fact]
    public void QueryReplacementRejectsHeldAutomaticWindowWithoutResettingEditorDraft() => RunBoardUiTest(async () =>
    {
        var scenario = new AutomaticRecoveryScenario();
        var held = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.FreshRead = (query, _) =>
        {
            if (query.Query == "changed") return null;
            started.TrySetResult();
            return held.Task;
        };
        await scenario.InitializeAsync();
        scenario.Model.NewTask("Open");
        scenario.Model.CurrentTask.Title = "Keep query-independent draft";
        await scenario.FailContinuationAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        scenario.Model.SearchQuery = "changed";
        scenario.Model.CancelPendingCardQuery();
        await Task.Yield(); // Drain the canceled debounce callback on the owning test UI context.
        await scenario.Model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        held.SetResult(scenario.Page(new() { AnchorTaskId = 242 }, new() { PageSize = 50 }));
        await WaitForAutomaticBoardRecoveryAsync(scenario.Model);
        Assert.Equal(50, scenario.Column.Cards.Count);
        Assert.Equal("1", scenario.Column.Cards[0].Id);
        Assert.Equal("changed", scenario.Model.SearchQuery);
        Assert.Equal("Keep query-independent draft", scenario.Model.CurrentTask.Title);
        Assert.True(scenario.Model.IsPaneOpen);
        Assert.False(scenario.Column.HasPagingError);
    });

    [Fact]
    public void ReceiptAffectedPrefixIsNotShortenedOrAnchoredAtItsInjectedHead() => RunBoardUiTest(async () =>
    {
        var scenario = new AutomaticRecoveryScenario();
        await scenario.InitializeAsync();
        scenario.Column.ViewportTaskId = 290;
        await scenario.Column.LoadMoreCommand!.ExecuteAsync(null);
        Assert.True(scenario.Model.BoardTaskPages.Columns[0].Tasks.HasEarlierResults);
        var moved = scenario.Column.Cards.Single(card => card.Id == "250");
        var firstId = int.Parse(scenario.Column.Cards[0].Id);
        scenario.Column.Cards.Move(scenario.Column.Cards.IndexOf(moved), 0);
        scenario.MovePositionKey = -1024;
        scenario.OnWrite = () => scenario.ServerIds = new[] { 250 }.Concat(scenario.ServerIds.Where(id => id != 250)).ToArray();
        Assert.True(await scenario.Model.PersistCustomCardMoveAsync(new()
        {
            TaskId = 250, SourceColumn = "Open", TargetColumn = "Open", NewIndex = 0, BeforeTaskId = firstId
        }));
        Assert.True(scenario.Model.HasPendingCardMove(250));
        Assert.Equal("250", scenario.Model.BoardTaskPages.Columns[0].Tasks.Items[0].Id.ToString());
        scenario.Column.ViewportTaskId = 250;
        var held = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.FreshRead = (_, _) =>
        {
            if (scenario.FreshReads.Count != 1) return null;
            started.TrySetResult();
            return held.Task;
        };
        await scenario.FailRevisionRefreshAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(scenario.Model.HasPendingCardMove(250));
        Assert.Equal("250", scenario.Column.Cards[0].Id);
        Assert.Throws<InvalidOperationException>(scenario.Model.BoardTaskPages.VerifyReadOrWriteCooldown);
        held.SetResult(scenario.Page(new(), new() { PageSize = 50 }));
        await WaitForAutomaticBoardRecoveryAsync(scenario.Model);
        Assert.Equal(6, scenario.FreshReads.Count);
        Assert.All(scenario.FreshReads, query => Assert.Null(query.AnchorTaskId));
        Assert.Equal(300, scenario.Column.Cards.Count);
        Assert.Equal(250, scenario.Column.ViewportTaskId);
        Assert.Equal("250", scenario.Column.Cards[0].Id);
        Assert.False(scenario.Model.HasPendingCardMove(250));
        Assert.Equal(1, scenario.Writes);
    });

    [Fact]
    public void UnrelatedBadRequestIsNotAutomaticCursorRecoveryOrRepeatedRead() => RunBoardUiTest(async () =>
    {
        var scenario = new AutomaticRecoveryScenario();
        scenario.FreshRead = (_, _) => Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException(
            HttpStatusCode.BadRequest, "Invalid filter", "paging_query_invalid"));
        await scenario.InitializeAsync();
        await scenario.FailContinuationAsync();
        await WaitForAutomaticBoardRecoveryAsync(scenario.Model);
        Assert.Single(scenario.FreshReads);
        Assert.Equal(300, scenario.Column.Cards.Count);
        Assert.True(scenario.Column.HasPagingError);
        Assert.False(scenario.Model.BoardTaskPages.Columns[0].Tasks.RequiresRefresh);
        Assert.Equal(HttpStatusCode.BadRequest, scenario.Model.BoardTaskPages.Columns[0].Tasks.ErrorStatusCode);
        Assert.Throws<InvalidOperationException>(scenario.Model.BoardTaskPages.VerifyReadOrWriteCooldown);
    });

    [Fact]
    public void AcceptedRecoveryProofDoesNotBlockMovesAfterHeaderEvictionAndReverseNavigation() => RunBoardUiTest(async () =>
    {
        var version = 1;
        var writes = 0;
        var model = PagedBoardModel(effective: true, columnRead: _ =>
        {
            var args = TestProxy.CurrentArguments!;
            var request = Assert.IsType<PageRequest>(args[3]);
            var anchor = args[4] as int?;
            var before = args[5] as int?;
            var boundary = before is { } prior ? prior - 1 : 200;
            var offset = before.HasValue ? Math.Max(0, boundary - request.PageSize)
                : request.Cursor is { } cursor ? int.Parse(cursor.Split(':')[1][1..]) : (anchor ?? 1) - 1;
            var rows = Enumerable.Range(offset + 1, before.HasValue ? boundary - offset : Math.Min(request.PageSize, 200 - offset))
                .Select(id => MoveColumn(id, $"C{id}", 1000) with { GroupKey = "", DefaultCategory = "C1", FirstConfiguredColumnId = 1 }).ToArray();
            var next = before.HasValue ? offset > 0 ? $"v{version}:h{offset}" : null
                : offset + rows.Length < 200 ? $"v{version}:h{offset + rows.Length}" : null;
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>(rows, next, $"v{version}", request.Cursor is null ? 200 : null,
                IsAnchoredWindow: anchor.HasValue || before.HasValue));
        }, taskRead: _ =>
        {
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
            var request = Assert.IsType<PageRequest>(TestProxy.CurrentArguments[2]);
            if (request.Cursor is { } cursor && !cursor.StartsWith($"v{version}:", StringComparison.Ordinal))
                return Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException(HttpStatusCode.Conflict, "Changed", "paging_collection_changed"));
            var columnId = query.EffectiveColumnId!.Value;
            var baseId = columnId * 1000;
            var boundary = query.BeforeTaskId is { } prior ? prior - baseId - 1 : 1000;
            var offset = query.BeforeTaskId.HasValue ? Math.Max(0, boundary - request.PageSize)
                : request.Cursor is { } next ? int.Parse(next.Split(':')[1][1..])
                : query.AnchorTaskId is { } anchor ? anchor - baseId - 1 : 0;
            var rows = Enumerable.Range(baseId + offset + 1, query.BeforeTaskId.HasValue ? boundary - offset : Math.Min(request.PageSize, 1000 - offset))
                .Select(id => MoveSummary($"C{columnId}") with { Id = id, Title = $"Task {id}", PositionKey = id * 1024 }).ToArray();
            var continuation = query.BeforeTaskId.HasValue ? offset > 0 ? $"v{version}:t{offset}" : null
                : offset + rows.Length < 1000 ? $"v{version}:t{offset + rows.Length}" : null;
            return Task.FromResult(new PageDto<TaskSummaryDto>(rows, continuation, $"v{version}", request.Cursor is null ? 1000 : null,
                IsAnchoredWindow: query.AnchorTaskId.HasValue || query.BeforeTaskId.HasValue));
        }, mutation: method =>
        {
            Assert.Equal(nameof(KanbanTasker.Presentation.Services.IClientBoardTaskSession.MoveOwnedTaskAsync), method.Name);
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            Assert.Equal("v2", request.CollectionVersion);
            Assert.Equal(75, request.EffectiveColumnId);
            writes++;
            return Task.FromResult(new MoveTaskResultDto { Task = new() { Id = 75001, BoardId = 7, Category = "C75", PositionKey = 75001 * 1024 }, ClientMoveId = request.ClientMoveId });
        });
        await model.InitializeAsync();
        await model.LoadMoreBoardColumnsCommand.ExecuteAsync(null);
        var first = model.BoardColumns.Single(column => column.Id == 1);
        while (first.Cards.Count < 300) await first.LoadMoreCommand!.ExecuteAsync(null);
        first.IsViewportAnchor = true;
        first.ViewportTaskId = 1250;
        version = 2;
        await model.BoardTaskPages.Columns.First(column => column.Summary.Id == 1).Tasks.LoadMoreAsync();
        await WaitForAutomaticBoardRecoveryAsync(model);
        Assert.Equal(50, first.Cards.Count);
        model.BoardTaskPages.VerifyReadOrWriteCooldown();
        var visible = model.BoardColumns.Single(column => column.Id == 75);
        first.IsViewportAnchor = false;
        visible.IsViewportAnchor = true;
        await model.LoadMoreBoardColumnsCommand.ExecuteAsync(null);
        Assert.DoesNotContain(model.BoardColumns, column => column.Id == 1);
        Assert.True(model.BoardTaskPages.Catalog.HasEarlierResults);
        model.BoardTaskPages.VerifyReadOrWriteCooldown();
        await model.LoadPreviousBoardColumnsCommand.ExecuteAsync(null);
        Assert.Contains(model.BoardColumns, column => column.Id == 1);
        Assert.Same(visible, model.BoardColumns.Single(column => column.Id == 75));
        await visible.LoadMoreCommand!.ExecuteAsync(null);
        visible.ViewportTaskId = 75001;
        model.BoardTaskPages.VerifyReadOrWriteCooldown();
        Assert.True(await model.PersistCustomCardMoveAsync(new()
        {
            TaskId = 75001, SourceColumn = "C75", SourceColumnId = 75, TargetColumn = "C75", TargetColumnId = 75,
            NewIndex = 0, BeforeTaskId = 75002
        }));
        await WaitForAutomaticBoardRecoveryAsync(model);
        Assert.Equal(1, writes);
    });

    [Fact]
    public void CompleteAuthorizedHeaderRecoveryRetiresDeletedHeaderRequirementOnly() => RunBoardUiTest(async () =>
    {
        var version = 1;
        var writes = 0;
        var model = PagedBoardModel(effective: true, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>(
            version == 1
                ? [MoveColumn(1, "Open", 1) with { GroupKey = "", FirstConfiguredColumnId = 1 },
                   MoveColumn(2, "Done", 1) with { GroupKey = "", FirstConfiguredColumnId = 1 }]
                : [MoveColumn(2, "Done", 2) with { GroupKey = "", DefaultCategory = "Done", FirstConfiguredColumnId = 2 }],
            null, $"v{version}", version == 1 ? 2 : 1, IsAnchoredWindow: TestProxy.CurrentArguments![4] is int)), taskRead: _ =>
        {
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
            TaskSummaryDto[] rows = version == 1
                ? query.EffectiveColumnId == 1 ? [MoveSummary("Open")] : [MoveSummary("Done") with { Id = 88 }]
                : [MoveSummary("Open"), MoveSummary("Done") with { Id = 88 }];
            return Task.FromResult(new PageDto<TaskSummaryDto>(rows, null, $"v{version}", rows.Length));
        }, mutation: method =>
        {
            Assert.Equal(nameof(KanbanTasker.Presentation.Services.IClientBoardTaskSession.MoveOwnedTaskAsync), method.Name);
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            Assert.Equal(2, request.EffectiveColumnId);
            Assert.Equal("v2", request.CollectionVersion);
            writes++;
            return Task.FromResult(new MoveTaskResultDto { Task = new() { Id = 77, BoardId = 7, Category = "Done", PositionKey = 1024 }, ClientMoveId = request.ClientMoveId });
        });
        await model.InitializeAsync();
        model.BoardColumns[0].IsViewportAnchor = true;
        model.BoardColumns[0].ViewportTaskId = 77;
        version = 2;
        await model.BoardTaskPages.Columns.Single(column => column.Summary.Id == 2).Tasks.RefreshAsync();
        await WaitForAutomaticBoardRecoveryAsync(model);
        Assert.True(model.BoardTaskPages.Catalog.IsComplete);
        var remaining = Assert.Single(model.BoardColumns);
        Assert.Equal(2, remaining.Id);
        Assert.Equal(2, remaining.TotalCount);
        Assert.Equal(new[] { "77", "88" }, remaining.Cards.Select(card => card.Id));
        model.BoardTaskPages.VerifyReadOrWriteCooldown();
        Assert.True(await model.PersistCustomCardMoveAsync(new()
        {
            TaskId = 77, SourceColumn = "Done", SourceColumnId = 2, TargetColumn = "Done", TargetColumnId = 2,
            NewIndex = 0, BeforeTaskId = 88
        }));
        await WaitForAutomaticBoardRecoveryAsync(model);
        Assert.Equal(1, writes);
    });

    private static KanbanCardMoveRequest RecoveryMove() => new()
    {
        TaskId = 250, SourceColumn = "Open", TargetColumn = "Open", NewIndex = 249, AfterTaskId = 249, BeforeTaskId = 251
    };

    private sealed class AutomaticRecoveryScenario
    {
        private readonly int _status;
        public AutomaticRecoveryScenario(int status = 409)
        {
            _status = status;
            Model = PagedBoardModel(mutation: method =>
            {
                Assert.Equal(nameof(KanbanTasker.Presentation.Services.IClientBoardTaskSession.MoveOwnedTaskAsync), method.Name);
                Writes++;
                var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
                OnWrite?.Invoke();
                return Task.FromResult(new MoveTaskResultDto { Task = new() { Id = 250, BoardId = 7, Category = "Open", PositionKey = MovePositionKey }, ClientMoveId = request.ClientMoveId });
            }, columnRead: _ => Task.FromResult(new PageDto<BoardColumnSummaryDto>([MoveColumn(1, "Open", ServerIds.Length)], null, $"v{Version}", 1)),
                taskRead: _ => Read(Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]), Assert.IsType<PageRequest>(TestProxy.CurrentArguments[2])));
        }

        public BoardViewModel Model { get; }
        public KanbanBoardColumn Column => Assert.Single(Model.BoardColumns);
        public int Version { get; set; } = 1;
        public int Writes { get; private set; }
        public long MovePositionKey { get; set; } = 250 * 1024;
        public Action? OnWrite { get; set; }
        public int[] ServerIds { get; set; } = Enumerable.Range(1, 1000).ToArray();
        public List<TaskSearchOptions> FreshReads { get; } = [];
        public Func<TaskSearchOptions, PageRequest, Task<PageDto<TaskSummaryDto>>?>? FreshRead { get; set; }

        public async Task InitializeAsync()
        {
            await Model.InitializeAsync();
            while (Column.Cards.Count < 300) await Column.LoadMoreCommand!.ExecuteAsync(null);
            Column.IsViewportAnchor = true;
            Column.ViewportTaskId = 250;
            Column.ViewportTaskOffset = 7;
        }

        public async Task FailContinuationAsync()
        {
            Version = 2;
            await Model.BoardTaskPages.Columns[0].Tasks.LoadMoreAsync();
        }

        public async Task FailRevisionRefreshAsync()
        {
            Version = 2;
            await Model.BoardTaskPages.Columns[0].Tasks.RefreshAsync();
        }

        private Task<PageDto<TaskSummaryDto>> Read(TaskSearchOptions query, PageRequest request)
        {
            Assert.Equal(50, request.PageSize);
            if (request.Cursor is { } cursor && !cursor.StartsWith($"v{Version}:", StringComparison.Ordinal))
                return Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException((HttpStatusCode)_status,
                    "Rejected continuation", _status == 400 ? "paging_cursor_invalid" : "paging_collection_changed"));
            if (Version > 1 && Model.BoardTaskPages.Catalog.CollectionVersion == $"v{Version}")
            {
                FreshReads.Add(query);
                if (FreshRead?.Invoke(query, request) is { } read) return read;
            }
            return Task.FromResult(Page(query, request));
        }

        public PageDto<TaskSummaryDto> Page(TaskSearchOptions query, PageRequest request)
        {
            var boundary = query.BeforeTaskId is { } before ? Array.IndexOf(ServerIds, before) : ServerIds.Length;
            var offset = query.BeforeTaskId.HasValue ? Math.Max(0, boundary - request.PageSize)
                : request.Cursor is { } cursor ? int.Parse(cursor.Split(':')[1])
                : query.AnchorTaskId is { } anchor ? Array.IndexOf(ServerIds, anchor) : 0;
            if (offset < 0) throw new KanbanApiException(HttpStatusCode.NotFound, "Missing anchor", "paging_resource_not_found");
            var rows = ServerIds.Skip(offset).Take(query.BeforeTaskId.HasValue ? boundary - offset : request.PageSize)
                .Select(id => MoveSummary("Open") with { Id = id, Title = $"Card {id}", PositionKey = id == 250 ? MovePositionKey : id * 1024 }).ToArray();
            var next = query.BeforeTaskId.HasValue ? offset > 0 ? $"v{Version}:{offset}" : null
                : offset + rows.Length < ServerIds.Length ? $"v{Version}:{offset + rows.Length}" : null;
            return new(rows, next, $"v{Version}", request.Cursor is null ? ServerIds.Length : null,
                IsAnchoredWindow: query.AnchorTaskId.HasValue || query.BeforeTaskId.HasValue);
        }
    }
}
