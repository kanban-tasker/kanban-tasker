using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class AgendaChecklistCoordinatorTests
{
    private static TaskStepDto Step(int task = 1, bool complete = false) => new() { Id = 1, TaskId = task, Title = "Step", IsComplete = complete };
    private static PageDto<TaskStepDto> Page(int task = 1, bool complete = false) => new([Step(task, complete)], "next", "v1", 1000, StepCounts: new(complete ? 100 : 99));
    private static TaskCalendarItem Item(int task = 1) => new(new AgendaTaskDto { Id = task, WorkspaceId = 3, ChecklistCount = 1000, CompletedChecklistCount = 99 }, "Board");

    [Fact]
    public async Task CollapsedDuplicateKeepsBeginningAndCanSaveOutsideExpandedWindow()
    {
        var complete = false;
        var session = new Session
        {
            Read = (seek, size, _) =>
            {
                var start = seek.Cursor is { } cursor ? int.Parse(cursor) : (seek.AnchorTaskId ?? 1) - 1;
                return Task.FromResult(new PageDto<TaskStepDto>(Enumerable.Range(start + 1, Math.Min(size, 1000 - start))
                    .Select(id => new TaskStepDto { Id = id, TaskId = 1, Title = $"Step {id}", Position = id, IsComplete = id == 1 && complete }).ToArray(),
                    start + size < 1000 ? (start + size).ToString() : null, "v1", 1000,
                    IsAnchoredWindow: seek.AnchorTaskId.HasValue, StepCounts: new(complete ? 1 : 0)));
            },
            Save = step => { complete = step.IsComplete; return Task.FromResult(step); }
        };
        var state = new AgendaChecklistCoordinator(new Factory(session)).Get(Item());
        await state.ObserveAsync(false);
        await state.ObserveAsync(true);
        for (var i = 0; i < 8; i++)
        {
            state.VisibleStepId = state.Window.Items.Last().Id;
            await state.MoreAsync(false);
        }
        Assert.True(state.Window.Items[0].Id > 1);
        Assert.InRange(state.Window.Items.Count, 1, 300);
        Assert.Equal(new[] { 1, 2, 3 }, state.Preview.Select(step => step.Id));
        await state.ToggleAsync(1, true);
        Assert.Equal(1, session.Writes);
        Assert.True(state.Preview[0].IsComplete);
        Assert.Equal(1, state.Completed);
    }

    [Fact]
    public async Task SummaryReadStartedDuringSaveCannotPublishAfterHoldRelease()
    {
        var save = new TaskCompletionSource<TaskStepDto>();
        var stale = new TaskCompletionSource<PageDto<AgendaTaskDto>>();
        var session = new Session { Save = _ => save.Task };
        var coordinator = new AgendaChecklistCoordinator(new Factory(session));
        var state = coordinator.Get(Item());
        var summary = (AgendaTaskDto)Item().Task;
        var reads = 0;
        using var window = new ReversibleTaskWindowCollection<AgendaTaskDto>(task => task.Id);
        window.Reset((_, _) => ++reads == 1 ? Task.FromResult(new PageDto<AgendaTaskDto>([summary], null, "v1", 1)) : stale.Task,
            () => true, () => null);
        using var binding = coordinator.BindSummaryWindows(window);
        await window.LoadMoreAsync();
        await state.ObserveAsync(false);
        var writing = state.ToggleAsync(1, true);
        var reading = window.RefreshFromAsync(null, refillRetained: false);
        coordinator.Release(state);
        save.SetResult(Step(complete: true));
        await writing;
        stale.SetResult(new([new AgendaTaskDto { Id = 1, WorkspaceId = 3, CompletedChecklistCount = 99 }], null, "old", 1));
        await reading;
        Assert.Same(summary, Assert.Single(window.Items));
        Assert.Equal(100, summary.CompletedChecklistCount);
        Assert.Equal("v1", window.CollectionVersion);
    }

    [Fact]
    public async Task RefreshedSummaryFencesTheFirstPreviewWhileAnotherAppearanceStillReads()
    {
        var firstPage = new TaskCompletionSource<PageDto<TaskStepDto>>();
        var session = new Session { Read = (_, _, _) => firstPage.Task };
        var coordinator = new AgendaChecklistCoordinator(new Factory(session));
        var state = coordinator.Get(Item());
        var originalRead = state.ObserveAsync(false);
        session.Read = (_, _, _) => Task.FromResult(new PageDto<TaskStepDto>(
            [new() { Id = 1, TaskId = 1, Title = "New preview", IsComplete = true }], "next", "v2", 1001, StepCounts: new(100)));
        var refreshed = new TaskCalendarItem(new AgendaTaskDto { Id = 1, WorkspaceId = 3,
            ChecklistCount = 1001, CompletedChecklistCount = 100 }, "Board");

        Assert.Same(state, coordinator.Get(refreshed));
        await state.ObserveAsync(false);
        firstPage.SetResult(Page());
        await originalRead;

        Assert.Equal(1001, state.Total);
        Assert.Equal(100, state.Completed);
        Assert.Equal("New preview", Assert.Single(state.Window.Items).Title);
        Assert.Equal(2, session.Reads);
    }

    [Fact]
    public async Task FreshTaskPaneSummaryUpdatesCompactCountsAndReloadsDetailedPreview()
    {
        var session = new Session();
        var coordinator = new AgendaChecklistCoordinator(new Factory(session));
        var state = coordinator.Get(Item());
        await state.ObserveAsync(false);
        coordinator.Release(state);
        coordinator.Detach(state);
        var refreshed = new TaskCalendarItem(new AgendaTaskDto { Id = 1, WorkspaceId = 3,
            ChecklistCount = 1001, CompletedChecklistCount = 100 }, "Board");
        session.Read = (_, _, _) => Task.FromResult(new PageDto<TaskStepDto>(
            [new() { Id = 1, TaskId = 1, Title = "Edited in task pane", IsComplete = true }], "next", "v2", 1001, StepCounts: new(100)));

        Assert.Same(state, coordinator.Get(refreshed));
        Assert.Equal(1001, state.Total);
        Assert.Equal(100, state.Completed);
        Assert.Equal(1, session.Reads);
        await state.ObserveAsync(false);
        Assert.Equal(2, session.Reads);
        Assert.Equal("Edited in task pane", Assert.Single(state.Window.Items).Title);
        Assert.True(state.Window.Items[0].IsComplete);
    }

    [Fact]
    public async Task ChangedTaskTimestampInvalidatesEqualCountPreviewButDuplicateSummaryDoesNot()
    {
        var session = new Session();
        var coordinator = new AgendaChecklistCoordinator(new Factory(session));
        var original = Item();
        original.Task.UpdatedAt = DateTimeOffset.Parse("2026-10-30T12:00:00Z");
        var state = coordinator.Get(original);
        await state.ObserveAsync(false);
        coordinator.Release(state);
        coordinator.Detach(state);
        var changed = Item();
        changed.Task.UpdatedAt = original.Task.UpdatedAt.Value.AddMinutes(1);
        coordinator.Get(changed);
        await state.ObserveAsync(false);
        Assert.Equal(2, session.Reads);
        coordinator.Release(state);
        coordinator.Detach(state);
        coordinator.Get(changed);
        await state.ObserveAsync(false);
        Assert.Equal(2, session.Reads);
    }

    [Theory]
    [InlineData("#ffd43b", "#000000")]
    [InlineData("#ff5630", "#000000")]
    [InlineData("#5075bd", "#000000")]
    [InlineData("#ffffff", "#000000")]
    [InlineData("#000000", "#ffffff")]
    public void AgendaTagsChooseReadableText(string background, string foreground)
        => Assert.Equal(foreground, AgendaTagContrast.Foreground(background));

    [Fact]
    public async Task CancelledReconciliationDoesNotUnlockAnUncertainSave()
    {
        var session = new Session { Save = _ => Task.FromException<TaskStepDto>(new TimeoutException()) };
        var coordinator = new AgendaChecklistCoordinator(new Factory(session));
        var state = coordinator.Get(Item());
        await state.ObserveAsync(false);
        await state.ToggleAsync(1, true);
        coordinator.Release(state);

        await state.RefreshAsync();
        await state.ToggleAsync(1, true);

        Assert.True(state.IsUncertain);
        Assert.Equal(1, session.Writes);
        Assert.Equal(1, session.Reads);
    }

    [Fact]
    public async Task OverlappingSummaryHoldsFenceLateReadsUntilBothSavesSettle()
    {
        var firstSave = new TaskCompletionSource<TaskStepDto>();
        var secondSave = new TaskCompletionSource<TaskStepDto>();
        var staleRead = new TaskCompletionSource<PageDto<AgendaTaskDto>>();
        var firstSession = new Session { Save = _ => firstSave.Task };
        var secondSession = new Session(2) { Save = _ => secondSave.Task };
        var coordinator = new AgendaChecklistCoordinator(new Factory(firstSession, secondSession));
        var first = coordinator.Get(Item());
        var second = coordinator.Get(Item(2));
        var firstSummary = (AgendaTaskDto)Item().Task;
        var secondSummary = (AgendaTaskDto)Item(2).Task;
        var summaryPage = new PageDto<AgendaTaskDto>([firstSummary, secondSummary], null, "agenda-v1", 2);
        var reads = 0;
        using var window = new ReversibleTaskWindowCollection<AgendaTaskDto>(task => task.Id);
        window.Reset((_, _) => ++reads == 1 ? Task.FromResult(summaryPage) : staleRead.Task, () => true, () => null);
        using var binding = coordinator.BindSummaryWindows(window);
        await window.LoadMoreAsync();
        await first.ObserveAsync(false);
        await second.ObserveAsync(false);
        var stale = window.RefreshFromAsync(null, refillRetained: false);

        var writeOne = first.ToggleAsync(1, true);
        var writeTwo = second.ToggleAsync(1, true);
        coordinator.Release(first);
        coordinator.Release(second);
        firstSave.SetResult(Step(complete: true));
        await writeOne;
        Assert.Equal(100, firstSummary.CompletedChecklistCount);
        Assert.Equal(99, secondSummary.CompletedChecklistCount);
        staleRead.SetResult(new([new AgendaTaskDto { Id = 1, WorkspaceId = 3 }], null, "old", 1));
        await stale;
        Assert.Equal("agenda-v1", window.CollectionVersion);
        Assert.Equal(2, window.Items.Count);
        secondSave.SetResult(Step(2, true));
        await writeTwo;
        Assert.Equal(100, secondSummary.CompletedChecklistCount);
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task CompactDoesNotReadAndDuplicateVisibleRowsShareOnePreview()
    {
        var read = new TaskCompletionSource<PageDto<TaskStepDto>>();
        var session = new Session { Read = (_, _, _) => read.Task };
        var coordinator = new AgendaChecklistCoordinator(new Factory(session));
        var first = coordinator.Get(Item()); var second = coordinator.Get(Item());
        Assert.Same(first, second); Assert.Equal(0, session.Reads);
        var observe = first.ObserveAsync(false);
        await second.ObserveAsync(false);
        Assert.Equal(1, session.Reads); Assert.Equal(3, session.LastSize);
        read.SetResult(Page()); await observe;
        Assert.Equal(1000, first.Total); Assert.Equal(99, first.Completed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LastExpandedAppearanceReleasesDetailsWhileAnotherPreviewRemains(bool pendingSave)
    {
        var saved = new TaskCompletionSource<TaskStepDto>();
        var failRefresh = false;
        var session = new Session
        {
            Read = (_, size, _) => failRefresh
                ? Task.FromException<PageDto<TaskStepDto>>(new IOException("Offline"))
                : Task.FromResult(new PageDto<TaskStepDto>(Enumerable.Range(1, size)
                    .Select(id => new TaskStepDto { Id = id, TaskId = 1, Title = $"Step {id}", Position = id }).ToArray(),
                    "next", "v1", 1000, StepCounts: new(99))),
            Save = _ => saved.Task
        };
        var coordinator = new AgendaChecklistCoordinator(new Factory(session));
        var state = coordinator.Get(Item());
        await state.ObserveAsync(false);
        await state.ObserveAsync(true);
        Assert.Equal(50, state.Window.Items.Count);

        var write = pendingSave ? state.ToggleAsync(1, true) : Task.CompletedTask;
        coordinator.Release(state, expanded: true);
        if (pendingSave)
        {
            failRefresh = true;
            saved.SetResult(Step(complete: true));
        }
        await write;

        Assert.Equal(1, state.Readers);
        Assert.Equal(3, state.Window.Items.Count);
        Assert.Equal(pendingSave, state.Window.Items[0].IsComplete);
        Assert.Equal(pendingSave ? 100 : 99, state.Completed);
    }

    [Fact]
    public async Task CancelsOldReadBeforeWriteAndPreservesConfirmedReceiptWhenRefreshFails()
    {
        var stale = new TaskCompletionSource<PageDto<TaskStepDto>>();
        var count = 0;
        var session = new Session { Read = (_, _, _) => ++count switch { 1 => Task.FromResult(Page()), 2 => stale.Task, _ => Task.FromException<PageDto<TaskStepDto>>(new IOException("Offline")) } };
        var coordinator = new AgendaChecklistCoordinator(new Factory(session));
        var state = coordinator.Get(Item()); await state.ObserveAsync(false);
        var refresh = state.RefreshAsync();
        var receipts = 0; coordinator.StepSaved += (_, _) => receipts++;
        await state.ToggleAsync(1, true);
        stale.SetResult(Page()); await refresh;
        Assert.Equal(1, session.Writes); Assert.Equal(1, receipts);
        Assert.True(state.Window.Items.Single().IsComplete); Assert.Equal(100, state.Completed);
        Assert.True(state.Window.HasError); Assert.False(state.IsPending);
    }

    [Fact]
    public async Task PendingSaveSurvivesReleaseAndRepeatedClicksDoNotResubmit()
    {
        var saved = new TaskCompletionSource<TaskStepDto>();
        var session = new Session { Save = _ => saved.Task };
        var coordinator = new AgendaChecklistCoordinator(new Factory(session));
        var state = coordinator.Get(Item()); await state.ObserveAsync(false);
        var pending = state.ToggleAsync(1, true);
        await state.ToggleAsync(1, true);
        coordinator.Release(state); coordinator.Detach(state);
        Assert.True(state.IsPending); Assert.Equal(1, session.Writes);
        saved.SetResult(Step(complete: true)); await pending;
        Assert.Equal(100, state.Completed); Assert.True(state.Window.Items.Single().IsComplete);
    }

    [Fact]
    public async Task UncertainSaveRequiresAnAuthoritativeReadBeforeAnotherWrite()
    {
        var session = new Session { Save = _ => Task.FromException<TaskStepDto>(new TimeoutException()) };
        var state = new AgendaChecklistCoordinator(new Factory(session)).Get(Item());
        await state.ObserveAsync(false); await state.ToggleAsync(1, true); await state.ToggleAsync(1, true);
        Assert.True(state.IsUncertain); Assert.Equal(1, session.Writes);
        session.Read = (_, _, _) => Task.FromResult(Page(complete: true));
        await state.RefreshAsync();
        Assert.False(state.IsUncertain); Assert.Equal(100, state.Completed); Assert.Equal(1, session.Writes);
    }

    [Fact]
    public async Task OwnerReplacementRejectsLateReceiptAndNeverWritesThroughTheNewScope()
    {
        var owned = new TaskCompletionSource<TaskStepDto>();
        var session = new Session { Owned = _ => owned.Task };
        var coordinator = new AgendaChecklistCoordinator(new Factory(session));
        var state = coordinator.Get(Item()); await state.ObserveAsync(false);
        var pending = state.ToggleAsync(1, true);
        session.Current = false;
        owned.SetResult(Step()); await pending;
        Assert.Equal(0, session.Writes); Assert.False(state.CanToggle);
    }

    [Fact]
    public async Task ReadAdmissionIsBoundedAndQueuedReleasedRowsNeverRead()
    {
        var held = new TaskCompletionSource<PageDto<TaskStepDto>>();
        var sessions = Enumerable.Range(1, 8).Select(id => new Session(id) { Read = (_, _, _) => held.Task }).ToArray();
        var coordinator = new AgendaChecklistCoordinator(new Factory(sessions));
        var states = Enumerable.Range(1, 8).Select(id => coordinator.Get(Item(id))).ToArray();
        var reads = states.Select(state => state.ObserveAsync(false)).ToArray();
        Assert.Equal(4, sessions.Sum(session => session.Reads));
        foreach (var state in states.Skip(4)) coordinator.Release(state);
        held.SetResult(Page()); await Task.WhenAll(reads);
        Assert.Equal(4, sessions.Sum(session => session.Reads));
    }

    [Fact]
    public void PreferencesAreTypedIndependentAndDefaultToCompact()
    {
        var settings = new Settings(); var preferences = new AgendaDisplayPreferences(settings);
        foreach (var page in Enum.GetValues<AgendaDisplayPage>()) Assert.Equal(AgendaDisplayMode.Compact, preferences.Read(page));
        preferences.Write(AgendaDisplayPage.Today, AgendaDisplayMode.Detailed);
        Assert.Equal(AgendaDisplayMode.Detailed, new AgendaDisplayPreferences(settings).Read(AgendaDisplayPage.Today));
        Assert.Equal(AgendaDisplayMode.Compact, preferences.Read(AgendaDisplayPage.Overview));
        settings.Set(AgendaDisplayPreferences.Key(AgendaDisplayPage.Calendar), "invalid");
        Assert.Equal(AgendaDisplayMode.Compact, preferences.Read(AgendaDisplayPage.Calendar));
    }

    [Fact]
    public async Task CollapsingRetainsConfirmedPreviewWhenTheNewReadFails()
    {
        var rows = Enumerable.Range(1, 50).Select(id => new TaskStepDto { Id = id, TaskId = 1, Title = $"Step {id}" }).ToArray();
        var session = new Session { Read = (_, _, _) => Task.FromResult(new PageDto<TaskStepDto>(rows, "next", "v1", 1000, StepCounts: new(99))) };
        var state = new AgendaChecklistCoordinator(new Factory(session)).Get(Item());
        await state.ObserveAsync(true);
        Assert.Equal(50, state.Window.Items.Count);
        session.Read = (_, _, _) => Task.FromException<PageDto<TaskStepDto>>(new IOException("Offline"));
        await state.SetExpandedAsync(false);
        Assert.Equal(3, state.Window.Items.Count); Assert.Equal(99, state.Completed);
        Assert.True(state.Window.HasError); Assert.Equal(3, session.LastSize);
    }

    [Fact]
    public async Task InactivePreviewRetentionIsLimitedToFiftyTasks()
    {
        var sessions = Enumerable.Range(1, 60).Select(id => new Session(id)).ToArray();
        var coordinator = new AgendaChecklistCoordinator(new Factory(sessions));
        AgendaChecklistState? first = null;
        for (var id = 1; id <= 60; id++)
        {
            var state = coordinator.Get(Item(id));
            if (id == 1) first = state;
            await state.ObserveAsync(false); coordinator.Release(state); coordinator.Detach(state);
        }
        var renewed = coordinator.Get(Item());
        Assert.NotSame(first, renewed);
        await renewed.ObserveAsync(false);
        Assert.Equal(2, sessions[0].Reads); Assert.Equal(1, sessions[59].Reads);
    }

    [Fact]
    public async Task CompactRowsKeepCountsWithoutPinningInactivePreviews()
    {
        var sessions = Enumerable.Range(1, 60).Select(id => new Session(id)).ToArray();
        var coordinator = new AgendaChecklistCoordinator(new Factory(sessions));
        var states = new List<AgendaChecklistState>();
        for (var id = 1; id <= 60; id++)
        {
            var state = coordinator.Get(Item(id));
            states.Add(state);
            await state.ObserveAsync(false);
            coordinator.Release(state);
        }

        Assert.Empty(states[0].Window.Items);
        Assert.Equal(99, states[0].Completed);
        Assert.Single(states[59].Window.Items);
        await states[0].ObserveAsync(false);

        Assert.Equal(2, sessions[0].Reads);
        Assert.Single(states[0].Window.Items);
    }

    private sealed class Settings : ISettingsService
    {
        private readonly Dictionary<string, object> _values = [];
        public event EventHandler<string>? SettingChanged;
        public T Get<T>(string key, T defaultValue) => _values.TryGetValue(key, out var value) && value is T typed ? typed : defaultValue;
        public void Set<T>(string key, T value) { _values[key] = value!; SettingChanged?.Invoke(this, key); }
    }
    private sealed class Factory(params Session[] sessions) : IAgendaChecklistSessionFactory
    { public IAgendaChecklistSession Capture(int workspaceId, int taskId) => sessions.Single(session => session.TaskId == taskId); }
    private sealed class Session(int task = 1) : IAgendaChecklistSession
    {
        public string Identity => $"owner:3:{task}";
        public int WorkspaceId => 3;
        public int TaskId => task;
        public bool Current = true;
        public bool IsCurrent => Current;
        public int Reads, Writes, LastSize;
        public Func<TaskWindowRead, int, CancellationToken, Task<PageDto<TaskStepDto>>> Read = (_, _, _) => Task.FromResult(Page(task));
        public Func<int, Task<TaskStepDto>> Owned = _ => Task.FromResult(Step(task));
        public Func<TaskStepDto, Task<TaskStepDto>> Save = step => Task.FromResult(step);
        public Task<PageDto<TaskStepDto>> ReadAsync(TaskWindowRead seek, int pageSize, CancellationToken cancellationToken) { Reads++; LastSize = pageSize; return Read(seek, pageSize, cancellationToken); }
        public Task<TaskStepDto> ReadOwnedStepAsync(int stepId) => Owned(stepId);
        public Task<TaskStepDto> SaveAsync(TaskStepDto step) { Writes++; return Save(step); }
    }
}
