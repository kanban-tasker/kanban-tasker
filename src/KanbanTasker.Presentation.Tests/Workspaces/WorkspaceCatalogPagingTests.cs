using System.Net;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class WorkspaceCatalogPagingTests
{
    [Fact]
    public async Task InitialLoadShowsFeedbackThenEmptyResultsRemoveIt()
    {
        var service = DispatchProxy.Create<IPagedSelection, PageSource>();
        var source = (PageSource)(object)service;
        var response = new TaskCompletionSource<PageDto<WorkspaceDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Read = (_, _) => response.Task;
        using var model = new WorkspacesViewModel(service, Session());

        var load = model.InitializeAsync();

        Assert.True(model.WorkspacePages.IsLoading);
        Assert.True(model.WorkspacePages.HasStatus);
        Assert.False(model.LoadMoreWorkspacesCommand.CanExecute(null));

        response.SetResult(new([], null, "empty", 0, new(0, 0)));
        await load;

        Assert.Empty(model.VisibleWorkspaces);
        Assert.True(model.IsEmpty);
        Assert.False(model.WorkspacePages.HasStatus);
        Assert.False(model.LoadMoreWorkspacesCommand.CanExecute(null));
    }

    [Fact]
    public async Task ContinuationPreservesVisibleRowsAndClearsFeedbackOnCompletion()
    {
        var service = DispatchProxy.Create<IPagedSelection, PageSource>();
        var source = (PageSource)(object)service;
        using var model = new WorkspacesViewModel(service, Session());
        await model.InitializeAsync();

        var response = new TaskCompletionSource<PageDto<WorkspaceDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Read = (_, _) => response.Task;
        var load = model.LoadMoreWorkspacesCommand.ExecuteAsync(null);

        Assert.Equal(1, Assert.Single(model.VisibleWorkspaces).Id);
        Assert.True(model.WorkspacePages.HasStatus);
        Assert.False(model.LoadMoreWorkspacesCommand.CanExecute(null));

        response.SetResult(new([new() { Id = 2, Name = "Second" }], null, "v1"));
        await load;

        Assert.Equal(new[] { 1, 2 }, model.VisibleWorkspaces.Select(row => row.Id));
        Assert.True(model.WorkspacePages.IsComplete);
        Assert.False(model.WorkspacePages.HasStatus);
    }

    [Fact]
    public async Task ChangedCatalogContinuationRebasesOnceAtActualVisibleWorkspace()
    {
        var service = DispatchProxy.Create<IPagedSelection, PageSource>();
        var source = (PageSource)(object)service;
        source.ReadWindow = (page, _, anchor, before) => page.Cursor is not null
            ? throw new KanbanApiException(HttpStatusCode.Conflict, "Changed", "paging_collection_changed")
            : Task.FromResult(DiscoveryWindow(page, anchor, before));
        using var model = new WorkspacesViewModel(service, Session());
        await model.InitializeAsync();
        model.RememberVisibleWorkspace(20);
        await model.LoadMoreWorkspacesCommand.ExecuteAsync(null);
        Assert.Equal(3, source.Requests.Count);
        Assert.Equal(20, source.Anchors.Last());
        Assert.Equal(20, model.VisibleWorkspaces[0].Id);
        Assert.False(model.WorkspacePages.HasError);
        Assert.Equal(50, model.VisibleWorkspaces.Count);
    }

    [Fact]
    public async Task VisibleWorkspaceAnchorsRefreshAndContinuationUntilExplicitStart()
    {
        var service = DispatchProxy.Create<IPagedSelection, PageSource>();
        var source = (PageSource)(object)service;
        using var model = new WorkspacesViewModel(service, Session());
        await model.InitializeAsync();
        model.RememberVisibleWorkspace(1);
        await model.RefreshWorkspacePagesCommand.ExecuteAsync(null);
        Assert.Equal(1, source.Anchors.Last());
        model.RememberVisibleWorkspace(99);
        await model.LoadMoreWorkspacesCommand.ExecuteAsync(null);
        Assert.Equal(1, source.Anchors.Last());
        await model.StartOfWorkspacesCommand.ExecuteAsync(null);
        Assert.Null(source.Anchors.Last());
        model.RememberVisibleWorkspace(1);
        model.SearchText = "new query";
        await model.ReloadAsync();
        Assert.Null(source.Anchors.Last());
    }

    [Fact]
    public async Task MissingWorkspaceAnchorClearsCachedRowsAndStartRemainsAvailable()
    {
        var service = DispatchProxy.Create<IPagedSelection, PageSource>();
        var source = (PageSource)(object)service;
        using var model = new WorkspacesViewModel(service, Session());
        await model.InitializeAsync();
        model.RememberVisibleWorkspace(1);
        source.Read = (_, _) => throw new KanbanApiException(HttpStatusCode.NotFound, "Unavailable");
        await model.RefreshWorkspacePagesCommand.ExecuteAsync(null);
        Assert.Empty(model.VisibleWorkspaces);
        Assert.True(model.StartOfWorkspacesCommand.CanExecute(null));
    }
    [Fact]
    public async Task FirstPageUsesAuthorizedGlobalCountsAndNextPageDoesNotReplaceThem()
    {
        var service = DispatchProxy.Create<IPagedSelection, PageSource>();
        var source = (PageSource)(object)service;
        using var model = new WorkspacesViewModel(service, Session());
        await model.InitializeAsync();
        Assert.Single(model.VisibleWorkspaces);
        Assert.Equal(80, model.ActiveCount);
        Assert.Equal(12, model.ArchivedCount);
        Assert.True(model.CanArchive);
        Assert.Single(source.Requests);
        await model.LoadMoreWorkspacesCommand.ExecuteAsync(null);
        Assert.Equal(2, model.VisibleWorkspaces.Count);
        Assert.Equal(80, model.ActiveCount);
        Assert.True(model.WorkspacePages.IsComplete);
        Assert.Equal(0, source.LegacyCalls);
    }

    [Fact]
    public async Task SearchAndArchiveAreServerQueriesRatherThanLoadedItemFilters()
    {
        var service = DispatchProxy.Create<IPagedSelection, PageSource>();
        var source = (PageSource)(object)service;
        using var model = new WorkspacesViewModel(service, Session());
        await model.InitializeAsync();
        model.SearchText = "far away";
        model.ShowArchived = true;
        source.Read = (_, filters) => Task.FromResult(new PageDto<WorkspaceDto>(
            [new() { Id = 300, Name = "Server matching description", ArchivedAt = DateTimeOffset.UtcNow }],
            null, "changed", 1, new(80, 12)));
        await model.ReloadAsync();
        Assert.Equal(300, Assert.Single(model.VisibleWorkspaces).Id);
        Assert.Equal("far away", source.Requests.Last().Filters.Query);
        Assert.Equal("archived", source.Requests.Last().Filters.Archive);
        Assert.Null(source.Requests.Last().Page.Cursor);
        Assert.Equal(80, model.ActiveCount);
    }

    [Fact]
    public async Task DelayedOldQueryCannotPublishIntoChangedSearch()
    {
        var service = DispatchProxy.Create<IPagedSelection, PageSource>();
        var source = (PageSource)(object)service;
        var old = new TaskCompletionSource<PageDto<WorkspaceDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Read = (_, _) => old.Task;
        using var model = new WorkspacesViewModel(service, Session());
        var load = model.InitializeAsync();
        model.SearchText = "new query";
        source.Read = (_, _) => Task.FromResult(new PageDto<WorkspaceDto>([new() { Id = 99 }], null, "new", 1, new(1, 0)));
        await model.ReloadAsync();
        old.SetResult(new([new() { Id = 1 }], null, "old", 1, new(80, 12)));
        await load;
        Assert.Equal(99, Assert.Single(model.VisibleWorkspaces).Id);
        Assert.Equal(1, model.ActiveCount);
    }

    [Fact]
    public async Task AccountReplacementAtPublishCannotExposePageRows()
    {
        var service = DispatchProxy.Create<IPagedSelection, PageSource>();
        var session = Session();
        var state = (WorkspacesViewModelTests.SessionProxy)(object)session;
        state.BeforeCommit = () => { state.Id = 99; state.Generation++; };
        using var model = new WorkspacesViewModel(service, session);
        await model.InitializeAsync();
        Assert.Empty(model.VisibleWorkspaces);
    }

    [Fact]
    public async Task TransientNextPageFailurePreservesCurrentRowsAndExposesExplicitRetry()
    {
        var service = DispatchProxy.Create<IPagedSelection, PageSource>();
        var source = (PageSource)(object)service;
        using var model = new WorkspacesViewModel(service, Session());
        await model.InitializeAsync();
        source.Read = (_, _) => throw new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Sensitive upstream details");
        await model.LoadMoreWorkspacesCommand.ExecuteAsync(null);
        Assert.Single(model.VisibleWorkspaces);
        Assert.True(model.WorkspacePages.HasError);
        Assert.True(model.WorkspacePages.HasStatus);
        Assert.True(model.LoadMoreWorkspacesCommand.CanExecute(null));
        Assert.DoesNotContain("Sensitive", model.WorkspacePages.Error);
        Assert.Equal(0, source.LegacyCalls);

        source.Read = (_, _) => Task.FromResult(new PageDto<WorkspaceDto>(
            [new() { Id = 1, Name = "First" }], null, "refreshed", 1, new(80, 12)));
        await model.RefreshWorkspacePagesCommand.ExecuteAsync(null);

        Assert.Equal(1, Assert.Single(model.VisibleWorkspaces).Id);
        Assert.False(model.WorkspacePages.HasError);
        Assert.False(model.WorkspacePages.HasStatus);
    }

    [Fact]
    public async Task ThousandWorkspaceRoundTripRetainsOnlyBoundedRowsAndFullArchiveCounts()
    {
        var service = DispatchProxy.Create<IPagedSelection, PageSource>();
        var source = (PageSource)(object)service;
        source.ReadWindow = (page, _, anchor, before) => Task.FromResult(DiscoveryWindow(page, anchor, before));
        using var model = new WorkspacesViewModel(service, Session());
        var observed = new HashSet<int>();
        await model.InitializeAsync();
        for (var reads = 0; reads < 40; reads++)
        {
            foreach (var row in model.VisibleWorkspaces) observed.Add(row.Id);
            Assert.InRange(model.WorkspacePages.Items.Count, 1, 300);
            Assert.InRange(model.VisibleWorkspaces.Count, 1, 300);
            Assert.Equal(1000, model.ActiveCount);
            Assert.Equal(12, model.ArchivedCount);
            if (!model.WorkspacePages.CanLoadMore) break;
            model.RememberVisibleWorkspace(model.VisibleWorkspaces[^1].Id);
            await model.LoadMoreWorkspacesCommand.ExecuteAsync(null);
        }
        Assert.Equal(1000, observed.Count);
        Assert.Equal(1000, model.VisibleWorkspaces[^1].Id);
        Assert.True(model.LoadPreviousWorkspacesCommand.CanExecute(null));
        observed.Clear();
        for (var reads = 0; reads < 40; reads++)
        {
            foreach (var row in model.VisibleWorkspaces) observed.Add(row.Id);
            Assert.InRange(model.VisibleWorkspaces.Count, 1, 300);
            Assert.Equal(1000, model.ActiveCount);
            if (!model.WorkspacePages.CanLoadPrevious) break;
            model.RememberVisibleWorkspace(model.VisibleWorkspaces[0].Id);
            await model.LoadPreviousWorkspacesCommand.ExecuteAsync(null);
        }
        Assert.Equal(1000, observed.Count);
        Assert.Equal(1, model.VisibleWorkspaces[0].Id);
        Assert.All(source.Requests, request => Assert.Equal(50, request.Page.PageSize));
        Assert.Contains(source.BeforeIds, id => id is > 1);
        Assert.Equal(0, source.LegacyCalls);
    }

    internal static PageDto<WorkspaceDto> DiscoveryWindow(PageRequest page, int? anchor, int? before)
    {
        var start = before.HasValue ? Math.Max(1, before.Value - 50) : anchor ?? 1;
        if (page.Cursor is { } cursor) start = int.Parse(cursor[2..]);
        var count = before.HasValue ? before.Value - start : Math.Min(50, 1001 - start);
        var rows = Enumerable.Range(start, count).Select(id => new WorkspaceDto { Id = id, Name = $"Workspace{id:D4}" }).ToArray();
        var next = before.HasValue ? start > 1 ? $"b:{Math.Max(1, start - 50)}" : null
            : start + count <= 1000 ? $"f:{start + count}" : null;
        return new(rows, next, "bounded-v1", page.Cursor is null ? 1000 : null,
            page.Cursor is null ? new(1000, 12) : null, IsAnchoredWindow: anchor.HasValue || before.HasValue);
    }

    private static IBackendSessionService Session() => DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
    public interface IPagedSelection : IWorkspaceSelectionService, IClientWorkspacePageReader;

    public class PageSource : DispatchProxy
    {
        public List<(PageRequest Page, DiscoveryPageFilters Filters)> Requests { get; } = [];
        public List<int?> Anchors { get; } = [];
        public List<int?> BeforeIds { get; } = [];
        public Func<PageRequest, DiscoveryPageFilters, int?, int?, Task<PageDto<WorkspaceDto>>>? ReadWindow { get; set; }
        public int LegacyCalls { get; private set; }
        public Func<PageRequest, DiscoveryPageFilters, Task<PageDto<WorkspaceDto>>> Read { get; set; } = (page, _) =>
            Task.FromResult(page.Cursor is null
                ? new PageDto<WorkspaceDto>([new() { Id = 1, Name = "First" }], "next", "v1", 2, new(80, 12))
                : new PageDto<WorkspaceDto>([new() { Id = 2, Name = "Second" }], null, "v1"));

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "ReadPageAsync")
            {
                var page = (PageRequest)args![0]!;
                var filters = (DiscoveryPageFilters)args[1]!;
                Requests.Add((page, filters));
                Anchors.Add((int?)args[4]);
                BeforeIds.Add((int?)args[5]);
                return ReadWindow?.Invoke(page, filters, (int?)args[4], (int?)args[5]) ?? Read(page, filters);
            }
            if (method?.Name is "InitializeAsync" or "LoadWorkspaceCatalogAsync") { LegacyCalls++; throw new InvalidOperationException("No full catalog read expected."); }
            if (method?.Name == "get_CurrentWorkspaceId") return (int?)1;
            if (method?.Name == "get_SelectedWorkspace") return new WorkspaceDto { Id = 1 };
            return method?.ReturnType == typeof(bool) ? false : null;
        }
    }
}
