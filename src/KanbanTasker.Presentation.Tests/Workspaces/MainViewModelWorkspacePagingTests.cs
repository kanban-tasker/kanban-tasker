using System.Reflection;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class MainViewModelWorkspaceSwitcherTests
{
    [Fact]
    public async Task SwitcherRefreshUsesVisibleAnchorAndClosingDiscardsWindow()
    {
        var service = DispatchProxy.Create<WorkspaceCatalogPagingTests.IPagedSelection, WorkspaceCatalogPagingTests.PageSource>();
        var source = (WorkspaceCatalogPagingTests.PageSource)(object)service;
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        var model = new MainViewModel(new FakeNavigationService(), new FakeBackendAvailabilityService(true), service, session);
        await model.LoadMoreSwitcherWorkspacesCommand.ExecuteAsync(null);
        model.RememberVisibleSwitcherWorkspace(1);
        await model.RefreshSwitcherWorkspacesCommand.ExecuteAsync(null);
        Assert.Equal(1, source.Anchors.Last());
        await model.LoadMoreSwitcherWorkspacesCommand.ExecuteAsync(null);
        Assert.Equal(1, source.Anchors.Last());
        model.RememberVisibleSwitcherWorkspace(1);
        model.CloseWorkspaceSwitcher();
        await model.LoadMoreSwitcherWorkspacesCommand.ExecuteAsync(null);
        Assert.Null(source.Anchors.Last());
        model.CloseWorkspaceSwitcher();
    }
    [Fact]
    public async Task PagedSwitcherLoadsIncrementallyAndSearchesUnloadedWorkspacesOnServer()
    {
        var service = DispatchProxy.Create<WorkspaceCatalogPagingTests.IPagedSelection, WorkspaceCatalogPagingTests.PageSource>();
        var source = (WorkspaceCatalogPagingTests.PageSource)(object)service;
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        var model = new MainViewModel(new FakeNavigationService(), new FakeBackendAvailabilityService(true), service, session);
        await model.LoadMoreSwitcherWorkspacesCommand.ExecuteAsync(null);
        Assert.Single(model.WorkspaceSwitcherItems);
        Assert.True(model.ShowWorkspaceSwitcherSearch);
        Assert.Single(source.Requests);
        await model.LoadMoreSwitcherWorkspacesCommand.ExecuteAsync(null);
        Assert.Equal(2, model.WorkspaceSwitcherItems.Count);
        Assert.Equal("next", source.Requests[1].Page.Cursor);

        model.WorkspaceSwitcherSearchText = "beyond the first page";
        source.Read = (_, _) => Task.FromResult(new PageDto<WorkspaceDto>([new() { Id = 77, Name = "Match" }], null, "query", 1));
        await model.RefreshSwitcherWorkspacesCommand.ExecuteAsync(null);
        Assert.Equal(77, Assert.Single(model.WorkspaceSwitcherItems).Id);
        Assert.Equal("beyond the first page", source.Requests.Last().Filters.Query);
        Assert.Null(source.Requests.Last().Page.Cursor);
        Assert.Equal(0, source.LegacyCalls);
        model.CloseWorkspaceSwitcher();
    }

    [Fact]
    public async Task ClosedSwitcherDiscardsUncancelablePageAndDoesNotFetchAnotherPage()
    {
        var service = DispatchProxy.Create<WorkspaceCatalogPagingTests.IPagedSelection, WorkspaceCatalogPagingTests.PageSource>();
        var source = (WorkspaceCatalogPagingTests.PageSource)(object)service;
        var pending = new TaskCompletionSource<PageDto<WorkspaceDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Read = (_, _) => pending.Task;
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        var model = new MainViewModel(new FakeNavigationService(), new FakeBackendAvailabilityService(true), service, session);
        var read = model.LoadMoreSwitcherWorkspacesCommand.ExecuteAsync(null);
        model.CloseWorkspaceSwitcher();
        pending.SetResult(new([new() { Id = 1 }], "next", "old", 80));
        await read;
        Assert.Empty(model.WorkspaceSwitcherItems);
        Assert.Null(model.WorkspaceSwitcherPages.TotalCount);
        Assert.Single(source.Requests);
    }

    [Fact]
    public async Task SwitcherAccountChangedAtPublicationCannotExposePreviousAccountRows()
    {
        var service = DispatchProxy.Create<WorkspaceCatalogPagingTests.IPagedSelection, WorkspaceCatalogPagingTests.PageSource>();
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        var state = (WorkspacesViewModelTests.SessionProxy)(object)session;
        state.BeforeCommit = () => { state.Id = 99; state.Generation++; };
        var model = new MainViewModel(new FakeNavigationService(), new FakeBackendAvailabilityService(true), service, session);
        await model.LoadMoreSwitcherWorkspacesCommand.ExecuteAsync(null);
        Assert.Empty(model.WorkspaceSwitcherItems);
        Assert.Null(model.WorkspaceSwitcherPages.TotalCount);
        model.CloseWorkspaceSwitcher();
    }
}
