using System.Reflection;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardsDiscoveryPagingTests
{
    [Theory]
    [InlineData(401, true)]
    [InlineData(402, true)]
    [InlineData(403, true)]
    [InlineData(404, false)]
    [InlineData(429, false)]
    [InlineData(503, false)]
    public async Task CatalogAuthorityLossRetiresOpenBoardButMissingAnchorAndTransientFailuresDoNot(int status, bool retire)
    {
        using var model = Create(out var source, out _);
        await ((IAsyncRelayCommand)model.LoadedCommand).ExecuteAsync(null);
        var selected = model.CurrentBoard;
        source.Read = (_, _) => throw new KanbanApiException((System.Net.HttpStatusCode)status, "Unavailable");
        await model.LoadMoreBoardsCommand.ExecuteAsync(null);
        Assert.Equal(retire, model.HasBoardCatalogAccessDenied);
        if (retire) Assert.Null(model.CurrentBoard);
        else Assert.Same(selected, model.CurrentBoard);
        Assert.Equal(2, source.Requests.Count);
    }

    [Fact]
    public async Task ChangedSidebarContinuationRebasesOnceWithoutClosingCurrentBoard()
    {
        using var model = Create(out var source, out _);
        source.ReadWindow = (page, _, anchor, before) =>
        {
            if (page.Cursor is not null)
                throw new KanbanApiException(System.Net.HttpStatusCode.Conflict, "Changed", "paging_collection_changed");
            var fixture = WorkspaceCatalogPagingTests.DiscoveryWindow(page, anchor, before);
            return Task.FromResult(new PageDto<BoardSummaryDto>(fixture.Items.Select(row => Summary(row.Id)).ToArray(),
                fixture.NextCursor, fixture.CollectionVersion, fixture.TotalCount, IsAnchoredWindow: fixture.IsAnchoredWindow));
        };
        await ((IAsyncRelayCommand)model.LoadedCommand).ExecuteAsync(null);
        var selected = model.CurrentBoard;
        model.RememberVisibleBoard(20);
        await model.LoadMoreBoardsCommand.ExecuteAsync(null);
        Assert.Equal(3, source.Requests.Count);
        Assert.Equal(20, model.BoardList[0].Board.ID);
        Assert.Same(selected, model.CurrentBoard);
        Assert.False(model.BoardPages.HasError);
        Assert.Equal(50, model.BoardList.Count);
    }

    [Fact]
    public async Task ThousandBoardRoundTripBoundsRowsAndKeepsOpenBoardOutsideCatalog()
    {
        using var model = Create(out var source, out _);
        source.ReadWindow = (page, _, anchor, before) =>
        {
            var fixture = WorkspaceCatalogPagingTests.DiscoveryWindow(page, anchor, before);
            return Task.FromResult(new PageDto<BoardSummaryDto>(fixture.Items.Select(row => Summary(row.Id)).ToArray(),
                fixture.NextCursor, fixture.CollectionVersion, fixture.TotalCount, fixture.Counts,
                IsAnchoredWindow: fixture.IsAnchoredWindow));
        };
        await ((IAsyncRelayCommand)model.LoadedCommand).ExecuteAsync(null);
        var open = model.CurrentBoard;
        var observed = new HashSet<int>();
        for (var reads = 0; reads < 40; reads++)
        {
            foreach (var board in model.BoardList) observed.Add(board.Board.ID);
            Assert.InRange(model.BoardList.Count, 1, 300);
            Assert.Same(open, model.CurrentBoard);
            if (!model.BoardPages.CanLoadMore) break;
            model.RememberVisibleBoard(model.BoardList[^1].Board.ID);
            await model.LoadMoreBoardsCommand.ExecuteAsync(null);
        }
        Assert.Equal(1000, observed.Count);
        Assert.DoesNotContain(open, model.BoardList);
        observed.Clear();
        for (var reads = 0; reads < 40; reads++)
        {
            foreach (var board in model.BoardList) observed.Add(board.Board.ID);
            Assert.InRange(model.BoardList.Count, 1, 300);
            Assert.Same(open, model.CurrentBoard);
            if (!model.BoardPages.CanLoadPrevious) break;
            model.RememberVisibleBoard(model.BoardList[0].Board.ID);
            await model.LoadPreviousBoardsCommand.ExecuteAsync(null);
        }
        Assert.Equal(1000, observed.Count);
        Assert.Equal(1, model.BoardList[0].Board.ID);
        Assert.Same(open, model.BoardList[0]);
        Assert.Equal(0, source.DetailReads);
        Assert.All(source.Requests, request => Assert.Equal(50, request.Page.PageSize));
        Assert.Contains(source.BeforeIds, id => id > 1);
        model.RememberVisibleBoard(20);
        var reset = model.BoardWindowResetGeneration;
        await model.StartOfBoardsCommand.ExecuteAsync(null);
        Assert.Equal(reset + 1, model.BoardWindowResetGeneration);
        Assert.Null(source.Anchors.Last());
        Assert.Same(open, model.CurrentBoard);
    }

    [Fact]
    public async Task BoardRefreshKeepsVisibleWindowSeparateFromSelectedBoard()
    {
        using var model = Create(out var source, out _);
        await ((IAsyncRelayCommand)model.LoadedCommand).ExecuteAsync(null);
        var selected = model.CurrentBoard;
        model.RememberVisibleBoard(1);
        await model.RefreshBoardPagesCommand.ExecuteAsync(null);
        Assert.Equal(1, source.Anchors.Last());
        Assert.Same(selected, model.CurrentBoard);
        model.RememberVisibleBoard(99);
        await model.LoadMoreBoardsCommand.ExecuteAsync(null);
        Assert.Equal(1, source.Anchors.Last());
        await model.StartOfBoardsCommand.ExecuteAsync(null);
        Assert.Null(source.Anchors.Last());
        model.RememberVisibleBoard(1);
        model.BoardSearchText = "new query";
        await model.RefreshBoardPagesCommand.ExecuteAsync(null);
        Assert.Null(source.Anchors.Last());
    }
    [Fact]
    public async Task DiscoveryLoadsSummariesIncrementallyWithoutReadingEveryBoardDetail()
    {
        using var model = Create(out var source, out _);
        await ((IAsyncRelayCommand)model.LoadedCommand).ExecuteAsync(null);
        var first = Assert.Single(model.BoardList);
        Assert.False(first.Board.HasCompleteDetails);
        Assert.Equal(0, source.DetailReads);
        Assert.Single(source.Requests);
        await model.LoadMoreBoardsCommand.ExecuteAsync(null);
        Assert.Equal(2, model.BoardList.Count);
        Assert.Same(first, model.BoardList[0]);
        Assert.Equal("next", source.Requests[1].Page.Cursor);
        await first.EnsureCompleteBoardAsync();
        Assert.Equal("Complete notes", first.Board.Notes);
        Assert.Equal(1, source.DetailReads);
    }

    [Fact]
    public async Task BoardSearchUsesServerScopeAndPreservesCurrentEditor()
    {
        using var model = Create(out var source, out _);
        await ((IAsyncRelayCommand)model.LoadedCommand).ExecuteAsync(null);
        var selected = model.CurrentBoard;
        source.Read = (_, _) => Task.FromResult(new PageDto<BoardSummaryDto>([Summary(77)], null, "search", 1));
        model.BoardSearchText = "Match beyond page one";
        await model.RefreshBoardPagesCommand.ExecuteAsync(null);
        Assert.Equal(77, Assert.Single(model.BoardList).Board.ID);
        Assert.Same(selected, model.CurrentBoard);
        Assert.Equal("Match beyond page one", source.Requests.Last().Filters.Query);
        Assert.Null(source.Requests.Last().Page.Cursor);
    }

    [Fact]
    public async Task OldAccountPageCannotPublishAfterSessionReplacement()
    {
        using var model = Create(out var source, out var session);
        await ((IAsyncRelayCommand)model.LoadedCommand).ExecuteAsync(null);
        var pending = new TaskCompletionSource<PageDto<BoardSummaryDto>>();
        source.Read = (_, _) => pending.Task;
        var read = model.LoadMoreBoardsCommand.ExecuteAsync(null);
        session.Id = 99;
        session.Generation++;
        session.Changed?.Invoke(null, new(BackendSessionChangeReason.IdentityChanged));
        pending.SetResult(new([Summary(44)], null, "v1"));
        await read;
        Assert.DoesNotContain(model.BoardList, board => board.Board.ID == 44);
        Assert.Empty(model.BoardList);
    }

    [Theory]
    [InlineData(true, "Account")]
    [InlineData(false, "Account & plan")]
    public void CloudRecoveryUsesTheAvailableAccountScreen(bool independent, string label)
    {
        using var model = Create(out _, out var session);
        session.ServerSignIn = independent;
        Assert.StartsWith($"Open {label} to refresh", model.CloudRecoveryText);
    }

    private static BoardsViewModel Create(out Source source, out WorkspacesViewModelTests.SessionProxy session)
    {
        var reader = DispatchProxy.Create<IPagedReader, Source>();
        source = (Source)(object)reader;
        var backend = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        session = (WorkspacesViewModelTests.SessionProxy)(object)backend;
        return new(Stub<IBoardServices>(), reader, Stub<ITaskServices>(), Stub<ITagServices>(), Stub<IListServices>(),
            Stub<ISettingsService>(), Stub<IBackendAvailabilityService>(), Stub<IClientBillingService>(),
            Stub<IWorkspaceSelectionService>(), Stub<IWorkspaceDataModeService>(), Stub<INavigationService>(),
            new KanbanApiClient(new HttpClient()), Stub<ITaskActivityRefreshNotifier>(), Stub<ILocalWorkspaceDataRefreshNotifier>(),
            Stub<IRecentTaskActivityContextStore>(), backendSession: backend);
    }

    private static T Stub<T>() where T : class => DispatchProxy.Create<T, Source>();
    private static BoardSummaryDto Summary(int id) => new(id, 11, $"Board {id}", "Preview", DateTimeOffset.UtcNow, null, 1000);
    public interface IPagedReader : IBoardReadService, IClientBoardPageReader, IClientBoardMutationSession;

    public class Source : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?>? Mutation;
        public int DetailReads;
        public List<(PageRequest Page, DiscoveryPageFilters Filters)> Requests { get; } = [];
        public List<int?> Anchors { get; } = [];
        public List<int?> BeforeIds { get; } = [];
        public Func<PageRequest, DiscoveryPageFilters, int?, int?, Task<PageDto<BoardSummaryDto>>>? ReadWindow;
        public Func<PageRequest, DiscoveryPageFilters, Task<PageDto<BoardSummaryDto>>> Read = (page, _) =>
            Task.FromResult(new PageDto<BoardSummaryDto>([Summary(page.Cursor is null ? 1 : 2)],
                page.Cursor is null ? "next" : null, "v1", 2));

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case "SaveOwnedBoardAsync":
                case "DeleteOwnedBoardAsync":
                    return Mutation?.Invoke(method, args) ?? throw new InvalidOperationException("Unexpected board mutation.");
                case "get_IsCloudMode": return true;
                case "get_CurrentMode": return WorkspaceDataMode.Cloud;
                case "get_CurrentWorkspaceId": return (int?)11;
                case "CheckAsync": return Task.FromResult(new BackendAvailabilitySnapshot(BackendAvailabilityState.Available, "https://test", ""));
                case "InitializeAsync": return Task.CompletedTask;
                case "GetBoardsAsync": throw new InvalidOperationException("Full catalog reads are forbidden in this test.");
                case "ReadBoardsPageAsync":
                    var page = (PageRequest)args![1]!;
                    var filters = (DiscoveryPageFilters)args[2]!;
                    Requests.Add((page, filters));
                    Anchors.Add((int?)args[5]);
                    BeforeIds.Add((int?)args[6]);
                    return ReadWindow?.Invoke(page, filters, (int?)args[5], (int?)args[6]) ?? Read(page, filters);
                case "ReadBoardMetadataAsync":
                    DetailReads++;
                    return Task.FromResult(new BoardMetadataDto((int)args![1]!, 11, "Board", "Complete notes", DateTimeOffset.UtcNow, null));
            }
            return method.ReturnType == typeof(void) || !method.ReturnType.IsValueType ? null : Activator.CreateInstance(method.ReturnType);
        }
    }
}
