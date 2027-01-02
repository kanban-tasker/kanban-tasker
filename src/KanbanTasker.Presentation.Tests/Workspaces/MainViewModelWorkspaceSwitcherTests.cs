using System.Collections.ObjectModel;
using System.Reflection;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

// The switcher test holds a real dispatcher callback after the debounce timer fires.
// Keep unrelated thread-pool work out of that scheduling window.
[CollectionDefinition(nameof(MainViewModelWorkspaceSwitcherTests), DisableParallelization = true)]
public sealed class WorkspaceSwitcherDispatchCollection { }

[Collection(nameof(MainViewModelWorkspaceSwitcherTests))]
public sealed partial class MainViewModelWorkspaceSwitcherTests
{
    [Fact]
    public async Task ClosingAfterTheSearchDelayDiscardsTheQueuedDispatcherCallback()
    {
        var service = DispatchProxy.Create<WorkspaceCatalogPagingTests.IPagedSelection, WorkspaceCatalogPagingTests.PageSource>();
        var source = (WorkspaceCatalogPagingTests.PageSource)(object)service;
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        var model = new MainViewModel(new FakeNavigationService(), new FakeBackendAvailabilityService(true), service, session);
        var dispatcher = new DelayedDispatcher();
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(dispatcher);
            model.WorkspaceSwitcherSearchText = "Draft";
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        var resume = await dispatcher.Pending.Task.WaitAsync(TimeSpan.FromSeconds(5));
        model.CloseWorkspaceSwitcher();
        resume();
        Assert.Empty(source.Requests);
        Assert.Empty(model.WorkspaceSwitcherItems);
    }

    private sealed class DelayedDispatcher : SynchronizationContext
    {
        public TaskCompletionSource<Action> Pending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void Post(SendOrPostCallback d, object? state) => Pending.TrySetResult(() => d(state));
    }

    [Fact]
    public async Task HostedSwitcherRoundTripBoundsRowsWithoutLosingExactCurrentWorkspace()
    {
        var service = DispatchProxy.Create<WorkspaceCatalogPagingTests.IPagedSelection, WorkspaceCatalogPagingTests.PageSource>();
        var source = (WorkspaceCatalogPagingTests.PageSource)(object)service;
        source.ReadWindow = (page, _, anchor, before) => Task.FromResult(
            WorkspaceCatalogPagingTests.DiscoveryWindow(page, anchor, before));
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        var model = new MainViewModel(new FakeNavigationService(), new FakeBackendAvailabilityService(true), service, session);
        var observed = new HashSet<int>();
        for (var reads = 0; reads < 40; reads++)
        {
            await model.LoadMoreSwitcherWorkspacesCommand.ExecuteAsync(null);
            foreach (var item in model.WorkspaceSwitcherItems) observed.Add(item.Id);
            Assert.InRange(model.WorkspaceSwitcherItems.Count, 1, 300);
            Assert.Equal(1, model.SelectedWorkspace!.Id);
            if (!model.WorkspaceSwitcherPages.CanLoadMore) break;
            model.RememberVisibleSwitcherWorkspace(model.WorkspaceSwitcherItems[^1].Id);
        }
        Assert.Equal(1000, observed.Count);
        Assert.DoesNotContain(model.WorkspaceSwitcherItems, item => item.Id == 1);
        observed.Clear();
        for (var reads = 0; reads < 40; reads++)
        {
            foreach (var item in model.WorkspaceSwitcherItems) observed.Add(item.Id);
            Assert.InRange(model.WorkspaceSwitcherItems.Count, 1, 300);
            if (!model.WorkspaceSwitcherPages.CanLoadPrevious) break;
            model.RememberVisibleSwitcherWorkspace(model.WorkspaceSwitcherItems[0].Id);
            await model.LoadPreviousSwitcherWorkspacesCommand.ExecuteAsync(null);
        }
        Assert.Equal(1000, observed.Count);
        Assert.True(model.WorkspaceSwitcherItems[0].IsCurrent);
        Assert.All(source.Requests, request => Assert.Equal(50, request.Page.PageSize));
        Assert.Equal(0, source.LegacyCalls);
        model.RememberVisibleSwitcherWorkspace(20);
        var generation = model.WorkspaceSwitcherResetGeneration;
        model.WorkspaceSwitcherSearchText = "replacement search";
        await model.RefreshSwitcherWorkspacesCommand.ExecuteAsync(null);
        Assert.Equal(generation + 1, model.WorkspaceSwitcherResetGeneration);
        Assert.Null(source.Anchors.Last());
        model.CloseWorkspaceSwitcher();
        Assert.Empty(model.WorkspaceSwitcherItems);
    }

    [Fact]
    public void PrepareAndSearch_UsesThresholdAndFiltersNamesAndDescriptions()
    {
        var workspaces = Enumerable.Range(1, 5)
            .Select(index => Workspace(index, $"Workspace {index}", index == 3 ? "Client launch" : string.Empty))
            .ToArray();
        var service = new FakeWorkspaceSelectionService(workspaces) { SelectedWorkspace = workspaces[0] };
        var viewModel = CreateViewModel(service);

        viewModel.PrepareWorkspaceSwitcher();

        Assert.False(viewModel.ShowWorkspaceSwitcherSearch);
        Assert.Equal(5, viewModel.WorkspaceSwitcherItems.Count);

        service.Workspaces.Add(Workspace(6, "Personal", "Home planning"));
        viewModel.PrepareWorkspaceSwitcher();
        viewModel.WorkspaceSwitcherSearchText = "CLIENT";

        Assert.True(viewModel.ShowWorkspaceSwitcherSearch);
        Assert.Single(viewModel.WorkspaceSwitcherItems);
        Assert.Equal(3, viewModel.WorkspaceSwitcherItems[0].Id);

        viewModel.WorkspaceSwitcherSearchText = "missing";
        Assert.True(viewModel.IsWorkspaceSwitcherEmpty);

        viewModel.ClearWorkspaceSwitcherSearch();
        Assert.Equal(6, viewModel.WorkspaceSwitcherItems.Count);
        Assert.False(viewModel.IsWorkspaceSwitcherEmpty);
    }

    [Fact]
    public async Task SelectionChange_ReconcilesCurrentItemWithoutRebuildingTheSwitcher()
    {
        var first = Workspace(1, "First", string.Empty);
        var second = Workspace(2, "Second", string.Empty);
        var service = new FakeWorkspaceSelectionService(first, second) { SelectedWorkspace = first };
        var viewModel = CreateViewModel(service);
        viewModel.PrepareWorkspaceSwitcher();
        var secondItem = viewModel.WorkspaceSwitcherItems.Single(item => item.Id == second.Id);

        await service.SelectWorkspaceAsync(second);

        Assert.False(viewModel.WorkspaceSwitcherItems.Single(item => item.Id == first.Id).IsCurrent);
        Assert.True(secondItem.IsCurrent);
        Assert.Same(secondItem, viewModel.WorkspaceSwitcherItems.Single(item => item.Id == second.Id));
    }

    [Theory]
    [InlineData(true, "Cloud workspaces", "Stored in Kanban cloud and subject to your plan limits.")]
    [InlineData(false, "Local workspaces", "Stored on this device. Cloud plan limits do not apply.")]
    public void Prepare_UsesActiveWorkspacesAndModeSpecificCopy(
        bool isCloudMode,
        string expectedHeading,
        string expectedDescription)
    {
        var active = Workspace(1, "Active", string.Empty);
        var archived = Workspace(2, "Archived", string.Empty, DateTimeOffset.UtcNow);
        var service = new FakeWorkspaceSelectionService(active, archived) { SelectedWorkspace = active };
        var viewModel = CreateViewModel(service, isCloudMode);

        viewModel.PrepareWorkspaceSwitcher();

        Assert.Single(viewModel.WorkspaceSwitcherItems);
        Assert.Equal(active.Id, viewModel.WorkspaceSwitcherItems[0].Id);
        Assert.Equal(expectedHeading, viewModel.WorkspaceSwitcherHeading);
        Assert.Equal(expectedDescription, viewModel.WorkspaceSwitcherDescription);
    }

    [Fact]
    public void LocalOnlyHidesAccountNavigationWithoutChangingRegularLocalMode()
    {
        var workspace = Workspace(1, "Workshop", string.Empty);
        var selection = new FakeWorkspaceSelectionService(workspace) { SelectedWorkspace = workspace };
        var local = new MainViewModel(new FakeNavigationService(), new FakeBackendAvailabilityService(false), selection,
            dataMode: new LocalOnlyMode());

        Assert.False(local.ShowAccountNavigation);
        Assert.Equal("Local workspaces", local.WorkspaceSwitcherHeading);
        Assert.Equal("Stored on this device.", local.WorkspaceSwitcherDescription);
        Assert.True(CreateViewModel(selection, isCloudMode: false).ShowAccountNavigation);
    }

    private sealed class LocalOnlyMode : IWorkspaceDataModeService
    {
        public event EventHandler? ModeChanged { add { } remove { } }
        public bool IsLocalOnly => true;
        public WorkspaceDataMode CurrentMode => WorkspaceDataMode.Local;
        public bool IsCloudMode => false;
        public Task SetModeAsync(WorkspaceDataMode mode) => throw new InvalidOperationException();
        public string GetSelectedWorkspaceSettingKey() => throw new InvalidOperationException();
    }

    private static MainViewModel CreateViewModel(
        FakeWorkspaceSelectionService service,
        bool isCloudMode = true) =>
        new(new FakeNavigationService(), new FakeBackendAvailabilityService(isCloudMode), service);

    private static WorkspaceDto Workspace(
        int id,
        string name,
        string description,
        DateTimeOffset? archivedAt = null) => new()
    {
        Id = id,
        Name = name,
        Description = description,
        ArchivedAt = archivedAt
    };

    private sealed class FakeBackendAvailabilityService(bool isCloudMode) : IBackendAvailabilityService
    {
        public bool IsCloudMode { get; } = isCloudMode;

        public Task<BackendAvailabilitySnapshot> CheckAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BackendAvailabilitySnapshot(
                BackendAvailabilityState.Available,
                "https://localhost",
                string.Empty));
    }

    private sealed class FakeNavigationService : INavigationService
    {
        public event Action<NavigationPageKeys>? PageKeyNavigated;
        public object MainFrame { get; set; } = new();
        public void NavigateTo(Type type) { }
        public void NavigateTo(Type type, object parameter) { }
        public void NavigateTo(NavigationPageKeys pageKey) => PageKeyNavigated?.Invoke(pageKey);
        public void NavigateTo(NavigationPageKeys pageKey, object parameter) => PageKeyNavigated?.Invoke(pageKey);
        public void NavigateToDefaultView() { }
        public void NavigateToSettings() { }
        public void NavigateBack() { }
    }

    private sealed class FakeWorkspaceSelectionService(params WorkspaceDto[] workspaces) : IWorkspaceSelectionService
    {
        public event EventHandler? SelectedWorkspaceChanged;
        public ObservableCollection<WorkspaceDto> Workspaces { get; } = new(workspaces);
        public WorkspaceDto? SelectedWorkspace { get; set; }
        public int? CurrentWorkspaceId => SelectedWorkspace?.Id;
        public bool IsLoaded => true;
        public bool IsBusy => false;
        public bool IsSignInRequired => false;
        public bool IsAccessEnded => false;
        public string StatusText => string.Empty;
        public string? LastOperationErrorCode => null;

        public Task InitializeAsync(bool force = false) => Task.CompletedTask;

        public Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(bool includeArchived) =>
            Task.FromResult<IReadOnlyList<WorkspaceDto>>([.. Workspaces]);

        public Task SelectWorkspaceAsync(WorkspaceDto? workspace)
        {
            SelectedWorkspace = workspace;
            SelectedWorkspaceChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public Task<WorkspaceDto?> CreateWorkspaceAsync(string name, string? description) =>
            Task.FromResult<WorkspaceDto?>(null);

        public Task<WorkspaceDto?> UpdateWorkspaceAsync(int workspaceId, string name, string? description) =>
            Task.FromResult<WorkspaceDto?>(null);

        public Task<bool> ArchiveWorkspaceAsync(int workspaceId) => Task.FromResult(false);

        public Task<WorkspaceDto?> RestoreWorkspaceAsync(int workspaceId) => Task.FromResult<WorkspaceDto?>(null);

        public Task<WorkspaceDto?> RenameSelectedWorkspaceAsync(string name, string? description) =>
            Task.FromResult(SelectedWorkspace);

        public Task<bool> ArchiveSelectedWorkspaceAsync() => Task.FromResult(false);
    }
}
