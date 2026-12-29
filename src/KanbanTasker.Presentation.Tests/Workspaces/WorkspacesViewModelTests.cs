using System.Collections.ObjectModel;
using System.Reflection;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class WorkspacesViewModelTests
{
    [Theory]
    [InlineData(WorkspaceCatalogState.Unavailable)]
    [InlineData(WorkspaceCatalogState.AccessRequired)]
    public async Task FailedReloadClearsPreviouslyDisplayedCatalog(WorkspaceCatalogState state)
    {
        var service = new FakeWorkspaceSelectionService(Workspace(1, "Original", ""));
        using var model = new WorkspacesViewModel(service);
        await model.InitializeAsync();
        Assert.Single(model.VisibleWorkspaces);
        service.CatalogResult = WorkspaceCatalogLoadResult.Failure(state, "Unavailable fixture");
        await model.InitializeAsync();
        Assert.Empty(model.VisibleWorkspaces);
        Assert.Equal(0, model.ActiveCount);
        Assert.Equal("Unavailable fixture", model.StatusText);
    }

    [Theory]
    [InlineData("return", false)]
    [InlineData("commit", false)]
    [InlineData("return", true)]
    [InlineData("commit", true)]
    public async Task CatalogConsumerRejectsReplacementAfterServiceReturn(string phase, bool sameAccount)
    {
        var session = DispatchProxy.Create<IBackendSessionService, SessionProxy>();
        var state = (SessionProxy)(object)session;
        void Replace() { state.Generation++; if (!sameAccount) state.Id = 99; }
        var catalog = new FakeWorkspaceSelectionService(Workspace(1, "Original private workspace", ""));
        if (phase == "return") catalog.BeforeCatalogReturn = Replace;
        else state.BeforeCommit = Replace;
        using var model = new WorkspacesViewModel(catalog, session);
        await model.InitializeAsync();
        Assert.Empty(model.VisibleWorkspaces);
        Assert.Equal(0, model.ActiveCount);
        Assert.False(model.IsBusy);
    }

    [Fact]
    public async Task AccountReplacementClearsPreviouslyDisplayedCatalog()
    {
        var session = DispatchProxy.Create<IBackendSessionService, SessionProxy>();
        var state = (SessionProxy)(object)session;
        using var model = new WorkspacesViewModel(new FakeWorkspaceSelectionService(Workspace(1, "Original", "")), session);
        await model.InitializeAsync();
        Assert.Single(model.VisibleWorkspaces);
        state.Generation++;
        state.Id = 99;
        state.Changed?.Invoke(null, new(BackendSessionChangeReason.SignedIn));
        // The captured UI synchronization context may dispatch the invalidation.
        await Task.Yield();
        model.SearchText = "Original";
        Assert.Empty(model.VisibleWorkspaces);
        Assert.Equal(0, model.ActiveCount);
    }

    public class SessionProxy : DispatchProxy
    {
        public bool ServerSignIn;
        public int Id = 7;
        public long Generation = 1;
        public Action? BeforeCommit;
        public EventHandler<BackendSessionChangedEventArgs>? Changed;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == "GetRememberedUser") return new AuthUserDto { Id = Id };
            if (method.Name == "get_UsesServerSignIn") return ServerSignIn;
            if (method.Name == "get_AuthenticationGeneration") return Generation;
            if (method.Name == "add_SessionChanged") Changed += (EventHandler<BackendSessionChangedEventArgs>)args![0]!;
            if (method.Name == "remove_SessionChanged") Changed -= (EventHandler<BackendSessionChangedEventArgs>)args![0]!;
            if (method.Name == nameof(IBackendSessionService.CommitAccountState))
            {
                BeforeCommit?.Invoke();
                if ((int)args![0]! != Id || (long)args[1]! != Generation) throw new OperationCanceledException();
                ((Action)args[2]!)();
            }
            return null;
        }
    }

    [Fact]
    public async Task InitializeAndFilter_SeparatesLifecycleTabsAndMatchesDescription()
    {
        var active = Workspace(1, "Personal", "Home planning");
        var archived = Workspace(2, "Client archive", "Finished launch", DateTimeOffset.UtcNow);
        var service = new FakeWorkspaceSelectionService(active, archived) { SelectedWorkspace = active };
        using var viewModel = new WorkspacesViewModel(service);

        await viewModel.InitializeAsync();

        Assert.Single(viewModel.VisibleWorkspaces);
        Assert.True(viewModel.VisibleWorkspaces[0].IsCurrent);
        Assert.Equal("Active (1)", viewModel.ActiveTabLabel);
        Assert.Equal("Archived (1)", viewModel.ArchivedTabLabel);

        viewModel.ShowArchived = true;
        viewModel.SearchText = "launch";

        Assert.Single(viewModel.VisibleWorkspaces);
        Assert.Equal(archived.Id, viewModel.VisibleWorkspaces[0].Id);
    }

    [Fact]
    public async Task Commands_UseExplicitWorkspaceTargetsAndRefreshManagementList()
    {
        var first = Workspace(1, "First", "");
        var second = Workspace(2, "Second", "");
        var archived = Workspace(3, "Archived", "", DateTimeOffset.UtcNow);
        var service = new FakeWorkspaceSelectionService(first, second, archived) { SelectedWorkspace = first };
        using var viewModel = new WorkspacesViewModel(service);
        await viewModel.InitializeAsync();

        await viewModel.UpdateAsync(second.Id, "Renamed", "Updated");
        await viewModel.ArchiveAsync(second.Id);
        await viewModel.RestoreAsync(archived.Id);

        Assert.Equal(second.Id, service.UpdatedWorkspaceId);
        Assert.Equal(second.Id, service.ArchivedWorkspaceId);
        Assert.Equal(archived.Id, service.RestoredWorkspaceId);
        Assert.True(service.IncludeArchivedReadCount >= 4);
    }

    [Fact]
    public async Task SelectionChange_ReconcilesCurrentBadgeWithoutResettingSearchOrTab()
    {
        var first = Workspace(1, "First", "");
        var second = Workspace(2, "Second", "");
        var service = new FakeWorkspaceSelectionService(first, second) { SelectedWorkspace = first };
        using var viewModel = new WorkspacesViewModel(service);
        await viewModel.InitializeAsync();
        viewModel.SearchText = "Second";

        await viewModel.MakeCurrentAsync(viewModel.VisibleWorkspaces.Single());

        Assert.Equal("Second", viewModel.SearchText);
        Assert.False(viewModel.ShowArchived);
        Assert.True(viewModel.VisibleWorkspaces.Single().IsCurrent);
        Assert.Equal("Second is now current.", viewModel.StatusText);
        Assert.False(viewModel.ShowRetryAction);
    }

    [Fact]
    public async Task MakeCurrent_DisablesWorkspaceActionsWhileSelectionIsInProgress()
    {
        var first = Workspace(1, "First", "");
        var second = Workspace(2, "Second", "");
        var service = new FakeWorkspaceSelectionService(first, second)
        {
            SelectedWorkspace = first,
            SelectionGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        using var viewModel = new WorkspacesViewModel(service);
        await viewModel.InitializeAsync();

        var selection = viewModel.MakeCurrentAsync(viewModel.VisibleWorkspaces.Single(item => item.Id == second.Id));
        await service.SelectionStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.True(viewModel.IsBusy);
        Assert.False(viewModel.CanInteract);
        Assert.False(viewModel.CanArchive);

        service.SelectionGate.SetResult(true);
        Assert.True(await selection);
        Assert.False(viewModel.IsBusy);
        Assert.True(viewModel.CanInteract);
        Assert.True(viewModel.CanArchive);
    }

    [Fact]
    public async Task FailedReload_ClearsLastDisplayedCatalogAndShowsRetry()
    {
        var workspace = Workspace(1, "Personal", "Home planning");
        var service = new FakeWorkspaceSelectionService(workspace) { SelectedWorkspace = workspace };
        using var viewModel = new WorkspacesViewModel(service);
        await viewModel.InitializeAsync();

        service.CatalogResult = WorkspaceCatalogLoadResult.Failure(
            WorkspaceCatalogState.Unavailable,
            "Cloud temporarily unavailable.");
        await viewModel.ReloadAsync();

        Assert.Empty(viewModel.VisibleWorkspaces);
        Assert.Equal("Cloud temporarily unavailable.", viewModel.StatusText);
        Assert.True(viewModel.ShowRetryAction);
    }

    [Fact]
    public async Task DeletionImpact_UsesExplicitArchivedWorkspaceTarget()
    {
        var active = Workspace(1, "Personal", "");
        var archived = Workspace(2, "Old client", "", DateTimeOffset.UtcNow);
        var impact = new WorkspaceDeletionImpactDto
        {
            WorkspaceId = archived.Id,
            WorkspaceName = archived.Name,
            BoardCount = 3,
            TaskCount = 18,
            AttachmentCount = 2,
            AttachmentBytes = 4096
        };
        var service = new FakeWorkspaceSelectionService(active, archived)
        {
            SelectedWorkspace = active,
            DeletionImpact = impact
        };
        using var viewModel = new WorkspacesViewModel(service);
        await viewModel.InitializeAsync();

        var result = await viewModel.GetDeletionImpactAsync(archived.Id);

        Assert.Same(impact, result);
        Assert.Equal(archived.Id, service.DeletionImpactWorkspaceId);
    }

    [Fact]
    public async Task PermanentDelete_RefreshesCatalogWithoutResettingArchivedSearch()
    {
        var active = Workspace(1, "Personal", "");
        var archived = Workspace(2, "Old client", "Finished launch", DateTimeOffset.UtcNow);
        var service = new FakeWorkspaceSelectionService(active, archived) { SelectedWorkspace = active };
        using var viewModel = new WorkspacesViewModel(service);
        await viewModel.InitializeAsync();
        viewModel.ShowArchived = true;
        viewModel.SearchText = "launch";

        var deleted = await viewModel.DeletePermanentlyAsync(archived.Id);

        Assert.True(deleted);
        Assert.Equal(archived.Id, service.DeletedWorkspaceId);
        Assert.True(viewModel.ShowArchived);
        Assert.Equal("launch", viewModel.SearchText);
        Assert.Empty(viewModel.VisibleWorkspaces);
    }

    private static WorkspaceDto Workspace(int id, string name, string description, DateTimeOffset? archivedAt = null) => new()
    {
        Id = id,
        Name = name,
        Description = description,
        ArchivedAt = archivedAt
    };

    private sealed class FakeWorkspaceSelectionService(params WorkspaceDto[] workspaces) : IWorkspaceSelectionService
    {
        private readonly List<WorkspaceDto> _all = [.. workspaces];

        public event EventHandler? SelectedWorkspaceChanged;
        public ObservableCollection<WorkspaceDto> Workspaces { get; } = new(workspaces.Where(item => item.ArchivedAt is null));
        public WorkspaceDto? SelectedWorkspace { get; set; }
        public int? CurrentWorkspaceId => SelectedWorkspace?.Id;
        public bool IsLoaded => true;
        public bool IsBusy => false;
        public bool IsSignInRequired => false;
        public bool IsAccessEnded => false;
        public string StatusText { get; private set; } = string.Empty;
        public string? LastOperationErrorCode => null;
        public int? UpdatedWorkspaceId { get; private set; }
        public int? ArchivedWorkspaceId { get; private set; }
        public int? RestoredWorkspaceId { get; private set; }
        public int? DeletionImpactWorkspaceId { get; private set; }
        public int? DeletedWorkspaceId { get; private set; }
        public int IncludeArchivedReadCount { get; private set; }
        public TaskCompletionSource<bool> SelectionStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool>? SelectionGate { get; init; }
        public WorkspaceCatalogLoadResult? CatalogResult { get; set; }
        public Action? BeforeCatalogReturn { get; set; }
        public WorkspaceDeletionImpactDto? DeletionImpact { get; init; }

        public Task InitializeAsync(bool force = false) => Task.CompletedTask;

        public Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(bool includeArchived)
        {
            if (includeArchived) IncludeArchivedReadCount++;
            return Task.FromResult<IReadOnlyList<WorkspaceDto>>(includeArchived ? [.. _all] : [.. _all.Where(item => item.ArchivedAt is null)]);
        }

        public Task<WorkspaceCatalogLoadResult> LoadWorkspaceCatalogAsync(bool includeArchived, CancellationToken cancellationToken = default)
        {
            if (includeArchived) IncludeArchivedReadCount++;
            BeforeCatalogReturn?.Invoke();
            return Task.FromResult(CatalogResult ?? WorkspaceCatalogLoadResult.Available(
                includeArchived ? [.. _all] : [.. _all.Where(item => item.ArchivedAt is null)]));
        }

        public void ClearSessionState() { }

        public async Task SelectWorkspaceAsync(WorkspaceDto? workspace)
        {
            SelectionStarted.TrySetResult(true);
            if (SelectionGate is not null)
            {
                await SelectionGate.Task;
            }

            SelectedWorkspace = workspace;
            SelectedWorkspaceChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task<WorkspaceDto?> CreateWorkspaceAsync(string name, string? description) => Task.FromResult<WorkspaceDto?>(null);

        public Task<WorkspaceDto?> UpdateWorkspaceAsync(int workspaceId, string name, string? description)
        {
            UpdatedWorkspaceId = workspaceId;
            return Task.FromResult<WorkspaceDto?>(_all.Single(item => item.Id == workspaceId));
        }

        public Task<bool> ArchiveWorkspaceAsync(int workspaceId)
        {
            ArchivedWorkspaceId = workspaceId;
            return Task.FromResult(true);
        }

        public Task<WorkspaceDto?> RestoreWorkspaceAsync(int workspaceId)
        {
            RestoredWorkspaceId = workspaceId;
            return Task.FromResult<WorkspaceDto?>(_all.Single(item => item.Id == workspaceId));
        }

        public Task<WorkspaceDeletionImpactDto?> GetWorkspaceDeletionImpactAsync(int workspaceId)
        {
            DeletionImpactWorkspaceId = workspaceId;
            return Task.FromResult(DeletionImpact);
        }

        public Task<bool> DeleteWorkspacePermanentlyAsync(int workspaceId)
        {
            DeletedWorkspaceId = workspaceId;
            _all.RemoveAll(item => item.Id == workspaceId);
            return Task.FromResult(true);
        }

        public Task<WorkspaceDto?> RenameSelectedWorkspaceAsync(string name, string? description) => Task.FromResult(SelectedWorkspace);
        public Task<bool> ArchiveSelectedWorkspaceAsync() => Task.FromResult(true);
    }
}
