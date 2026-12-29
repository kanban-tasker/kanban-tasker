using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoardCardChecklistTests
{
    [Fact]
    public void CollapsedFailedSaveHasDiscoverableRecovery()
    {
        var card = Card(2);
        var state = new BoardCardChecklist(card, (_, _) => Task.FromResult(Page(2)), () => true);
        Assert.True(state.BeginMutation());
        state.EndMutation(card.StepPreview[0], false);
        Assert.True(state.HasExpansion);
        Assert.Equal("Refresh steps", state.ExpansionText);
        Assert.False(state.CanToggle);
    }

    [Fact]
    public async Task AcceptedHeadReadReplacesCollapsedPreviewIncludingDeletedRows()
    {
        var card = Card();
        var changed = false;
        var state = new BoardCardChecklist(card, (seek, _) =>
        {
            Assert.Null(seek.AnchorTaskId);
            return Task.FromResult(changed ? new PageDto<TaskStepDto>(
                [new() { Id = 3, TaskId = 77, Title = "Renamed", Position = 1 }], null, "v2", 1, StepCounts: new(0)) : Page());
        }, () => true);
        await state.ToggleExpansionAsync();
        changed = true;
        await state.RefreshAsync();
        state.Release();
        Assert.Equal("Renamed", Assert.Single(state.Steps).Title);
        Assert.Equal(3, Assert.Single(card.StepPreview).Id);
        Assert.True(card.HasStepPreview);
        Assert.False(state.HasExpansion);
    }
    private static KanbanTaskCard Card(int total = 5) => new()
    {
        Id = "77", StepCount = total, HiddenStepCount = Math.Max(0, total - 3),
        StepPreview = Enumerable.Range(1, Math.Min(3, total)).Select(id => new KanbanStepPreview
            { Id = id, TaskId = 77, Title = $"Step {id}", Position = id }).ToArray()
    };

    private static PageDto<TaskStepDto> Page(int count = 5, bool complete = false) => new(
        Enumerable.Range(1, count).Select(id => new TaskStepDto
            { Id = id, TaskId = 77, Title = $"Step {id}", Position = id, IsComplete = complete && id == 1 }).ToArray(),
        null, complete ? "v2" : "v1", count, StepCounts: new(complete ? 1 : 0));

    [Fact]
    public async Task SupersededReadCannotPublishItsCountsOrUnlockAnUncertainMutation()
    {
        var old = new TaskCompletionSource<PageDto<TaskStepDto>>();
        var fresh = new TaskCompletionSource<PageDto<TaskStepDto>>();
        var reads = 0;
        var card = Card();
        var state = new BoardCardChecklist(card, (_, _) => ++reads == 1 ? Task.FromResult(Page()) : reads == 2 ? old.Task : fresh.Task, () => true);
        await state.ToggleExpansionAsync();
        Assert.True(state.BeginMutation());
        state.EndMutation(state.Steps[0], false);
        var obsolete = state.RefreshAsync();
        var current = state.RefreshAsync();
        old.SetResult(Page(complete: true));
        await obsolete;
        Assert.False(state.CanToggle);
        Assert.Equal(0, card.CompletedStepCount);
        fresh.SetResult(Page());
        await current;
        Assert.True(state.CanToggle);
        Assert.Equal(0, card.CompletedStepCount);
    }

    [Fact]
    public async Task ExpansionReadsOnlyOnDemandAndCollapseReleasesTheWindow()
    {
        var reads = 0;
        var card = Card();
        var state = new BoardCardChecklist(card, (_, _) => { reads++; return Task.FromResult(Page()); }, () => true);
        Assert.Equal(3, state.Steps.Count);
        Assert.Equal(0, reads);
        Assert.Equal("+2 more", state.ExpansionText);
        await state.ToggleExpansionAsync();
        Assert.Equal(5, state.Steps.Count);
        Assert.Equal("Show less", state.ExpansionText);
        await state.ToggleExpansionAsync();
        Assert.Equal(3, state.Steps.Count);
        Assert.Empty(state.Window.Items);
        await state.ToggleExpansionAsync();
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task PreWriteReadCannotUndoConfirmedStepOrCounts()
    {
        var pending = new TaskCompletionSource<PageDto<TaskStepDto>>();
        var card = Card();
        var state = new BoardCardChecklist(card, (_, _) => pending.Task, () => true);
        var expanding = state.ToggleExpansionAsync();
        Assert.True(state.BeginMutation());
        var step = card.StepPreview[0];
        step.IsComplete = true;
        card.CompletedStepCount = 1;
        state.EndMutation(step, true);
        pending.SetResult(Page());
        await expanding;
        Assert.True(state.Steps[0].IsComplete);
        Assert.Equal(1, card.CompletedStepCount);
        Assert.True(state.CanToggle);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CollapseDuringSaveRetainsOwnershipAndConfirmedState(bool reopen)
    {
        var card = Card();
        var state = new BoardCardChecklist(card, (_, _) => Task.FromResult(Page()), () => true);
        await state.ToggleExpansionAsync();
        Assert.True(state.BeginMutation());
        Assert.False(state.BeginMutation());
        state.Release();
        if (reopen) await state.ToggleExpansionAsync();
        Assert.False(state.CanToggle);
        card.StepPreview[0].IsComplete = true;
        state.EndMutation(card.StepPreview[0], true);
        Assert.True(state.Steps[0].IsComplete);
        Assert.True(state.CanToggle);
        if (!reopen) Assert.Empty(state.Window.Items);
    }

    [Fact]
    public async Task SuccessfulSaveSurvivesReadFailureAndUncertainSaveRequiresAcceptedReconciliation()
    {
        var fail = false;
        var complete = false;
        var card = Card();
        var state = new BoardCardChecklist(card, (_, _) => fail
            ? Task.FromException<PageDto<TaskStepDto>>(new TimeoutException()) : Task.FromResult(Page(complete: complete)), () => true);
        await state.ToggleExpansionAsync();
        var step = state.Steps[0];
        Assert.True(state.BeginMutation());
        step.IsComplete = true;
        card.CompletedStepCount = 1;
        state.EndMutation(step, true);
        fail = true;
        await state.RefreshAsync();
        Assert.True(state.HasError);
        Assert.True(state.Steps[0].IsComplete);
        Assert.Equal(1, card.CompletedStepCount);
        Assert.True(state.BeginMutation());
        state.EndMutation(step, false);
        Assert.False(state.CanToggle);
        await state.RefreshAsync();
        Assert.False(state.CanToggle);
        fail = false; complete = true;
        await state.RefreshAsync();
        Assert.True(state.CanToggle);
        Assert.False(state.HasError);
    }

    [Fact]
    public async Task OwnerChangeAndCollapseFenceLateExpansion()
    {
        var current = true;
        var pending = new TaskCompletionSource<PageDto<TaskStepDto>>();
        var state = new BoardCardChecklist(Card(), (_, _) => pending.Task, () => current);
        var reading = state.ToggleExpansionAsync();
        current = false;
        state.Release();
        pending.SetResult(Page());
        await reading;
        Assert.Empty(state.Window.Items);
        Assert.Equal(3, state.Steps.Count);
        Assert.False(state.CanToggle);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task DeniedReadClearsRowsAndDisablesWrites(HttpStatusCode code)
    {
        var deny = false;
        var state = new BoardCardChecklist(Card(), (_, _) => deny
            ? Task.FromException<PageDto<TaskStepDto>>(new KanbanApiException(code, "Denied")) : Task.FromResult(Page()), () => true);
        await state.ToggleExpansionAsync();
        deny = true;
        await state.RefreshAsync();
        Assert.Empty(state.Steps);
        Assert.False(state.CanToggle);
        Assert.True(state.HasError);
        state.Release();
        Assert.Empty(state.Steps);
        Assert.False(state.CanToggle);
        await state.ToggleExpansionAsync();
        Assert.Empty(state.Steps);
        Assert.False(state.CanToggle);
        deny = false;
        await state.RefreshAsync();
        Assert.NotEmpty(state.Steps);
        Assert.True(state.CanToggle);
    }

    [Fact]
    public async Task ThousandStepsUseFiftyItemPagesAndAtMostThreeHundredRetainedRowsBothWays()
    {
        var card = Card(1000);
        var state = new BoardCardChecklist(card, (seek, _) =>
        {
            var start = seek.Cursor is { } cursor ? int.Parse(cursor)
                : seek.BeforeTaskId is int before ? Math.Max(0, before - 51) : (seek.AnchorTaskId ?? 1) - 1;
            var count = seek.BeforeTaskId is int previous ? previous - 1 - start : Math.Min(50, 1000 - start);
            var next = seek.BeforeTaskId is not null ? start > 0 ? start.ToString() : null
                : start + count < 1000 ? (start + count).ToString() : null;
            return Task.FromResult(new PageDto<TaskStepDto>(Enumerable.Range(start + 1, count)
                .Select(id => new TaskStepDto { Id = id, TaskId = 77, Title = $"Step {id}", Position = id }).ToArray(),
                next, "v1", 1000, IsAnchoredWindow: seek.AnchorTaskId.HasValue || seek.BeforeTaskId.HasValue, StepCounts: new(500)));
        }, () => true);
        await state.ToggleExpansionAsync();
        var seen = new HashSet<int>();
        for (var i = 0; i < 30; i++)
        {
            Assert.InRange(state.Steps.Count, 1, 300);
            seen.UnionWith(state.Steps.Select(row => row.Id));
            if (!state.HasMore) break;
            await state.MoreCommand.ExecuteAsync(null);
        }
        Assert.Equal(1000, seen.Count);
        Assert.Equal(500, card.CompletedStepCount);
        for (var i = 0; i < 30 && state.HasPrevious; i++) await state.PreviousCommand.ExecuteAsync(null);
        Assert.Equal(1, state.Steps[0].Id);
        Assert.InRange(state.Steps.Count, 1, 300);
    }
}

public sealed partial class BoardViewModelStepTests
{
    [Fact]
    public async Task BoardInlineExpansionUsesOwnedPageAndSavesAnOffPreviewStepWithoutAgendaOrBoardRefresh()
    {
        var reads = 0;
        var writes = 0;
        var taskReads = 0;
        var model = PagedBoardModel(childRead: method =>
        {
            Assert.Equal(nameof(IClientTaskChildSession.ReadStepsPageAsync), method.Name);
            var args = TestProxy.CurrentArguments!;
            Assert.Equal(11, args[0]); Assert.Equal(77, args[1]);
            Assert.Equal(50, Assert.IsType<PageRequest>(args[2]).PageSize);
            reads++;
            return Task.FromResult(new PageDto<TaskStepDto>(Enumerable.Range(1, 5).Select(id =>
                new TaskStepDto { Id = id, TaskId = 77, Position = id, Title = $"Step {id}" }).ToArray(), null, "v1", 5, StepCounts: new(0)));
        }, mutation: method =>
        {
            var args = TestProxy.CurrentArguments!;
            if (method.Name == nameof(IClientTaskChildSession.ReadOwnedStepAsync))
            {
                Assert.Equal(4, args[2]);
                return Task.FromResult(new TaskStepDto { Id = 4, TaskId = 77, Title = "Step 4", Position = 4 });
            }
            Assert.Equal(nameof(IClientBoardTaskSession.SetOwnedStepCompletionAsync), method.Name);
            writes++;
            var step = Assert.IsType<TaskStepDto>(args[1]);
            Assert.True(step.IsComplete); Assert.Equal(4, step.Id);
            return Task.FromResult(step);
        }, taskRead: _ =>
        {
            taskReads++;
            return Task.FromResult(new PageDto<TaskSummaryDto>([new(77, 7, "Title", "Preview", "Open", 1024, "High", "", false, false,
                null, null, null, null, null, null, null, 5, 0, 0, 0, "None", "None", 1, "", null,
                [new(1, "Step 1", false, 1), new(2, "Step 2", false, 2), new(3, "Step 3", false, 3)])], null, "v1", 1));
        });
        await model.InitializeAsync();
        var card = Assert.Single(model.TaskDetails);
        Assert.Equal(0, reads);
        await card.Checklist!.ToggleExpansionAsync();
        var originalTaskReads = taskReads;
        await model.SetStepCompleteFromBoardAsync(card, card.Checklist.Steps[3], true);
        Assert.Equal(1, writes); Assert.Equal(1, reads); Assert.Equal(originalTaskReads, taskReads);
        Assert.True(card.Checklist.IsExpanded);
        Assert.True(card.Checklist.Steps[3].IsComplete);
        Assert.Equal(1, card.CompletedStepCount);
        Assert.False(model.IsPaneOpen);
    }
}
