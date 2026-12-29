using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class MicrosoftTodoViewModelTests
{
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task TodoDiscoveryThousandRowsStayBoundedAndReachBothEnds(bool workspace)
    {
        var (model, _, source) = await CreateWindowModelAsync();
        var seen = new HashSet<int>();
        for (var guard = 0; guard < 35; guard++)
        {
            var ids = workspace ? model.WorkspacePages.Items.Select(row => row.Id).ToArray() : model.BoardPages.Items.Select(row => row.Id).ToArray();
            seen.UnionWith(ids);
            Assert.InRange(ids.Length, 1, 300);
            Assert.Equal(ids.Length, workspace ? model.Workspaces.Count : model.Boards.Count);
            var more = workspace ? model.MoreWorkspacesCommand : model.MoreBoardsCommand;
            if (!more.CanExecute(null)) break;
            if (workspace) model.RememberDestinationWorkspace(ids[^1]); else model.RememberDestinationBoard(ids[^1]);
            await more.ExecuteAsync(null);
        }
        Assert.Equal(1000, seen.Count);
        for (var guard = 0; guard < 35; guard++)
        {
            var previous = workspace ? model.PreviousWorkspacesCommand : model.PreviousBoardsCommand;
            if (!previous.CanExecute(null)) break;
            var id = workspace ? model.WorkspacePages.Items[0].Id : model.BoardPages.Items[0].Id;
            if (workspace) model.RememberDestinationWorkspace(id); else model.RememberDestinationBoard(id);
            await previous.ExecuteAsync(null);
        }
        Assert.Equal(1, workspace ? model.WorkspacePages.Items[0].Id : model.BoardPages.Items[0].Id);
        Assert.Contains(source.Reads, row => row.Workspace == workspace && row.Before is > 0);
        Assert.All(source.Reads, row => Assert.Equal(50, row.Size));
    }

    [Fact]
    public async Task TodoOffpageSelectedScalarsSurviveQueryAndEvictionWithoutBecomingDiscoveryPins()
    {
        var (model, service, _) = await CreateWindowModelAsync();
        Assert.Equal(999, model.DefaultBoard?.Id);
        Assert.DoesNotContain(model.Boards, row => row.Id == 999);
        model.WorkspaceSearch = "Workspace 0999";
        await model.SearchWorkspacesCommand.ExecuteAsync(null);
        await model.LoadBoardsAsync(Assert.Single(model.Workspaces));
        Assert.Equal(999, model.DefaultWorkspace?.Id);
        model.WorkspaceSearch = "";
        await model.SearchWorkspacesCommand.ExecuteAsync(null);
        Assert.Equal(999, model.DefaultWorkspace?.Id);
        Assert.DoesNotContain(model.Workspaces, row => row.Id == 999);
        model.BoardSearch = "Board 0001";
        await model.SearchBoardsCommand.ExecuteAsync(null);
        Assert.Equal(999, model.DefaultBoard?.Id);
        Assert.DoesNotContain(model.Boards, row => row.Id == 999);
        await model.AddToKanbanAsync(service.GetCachedTasks()[0], new() { WorkspaceId = 999, BoardId = 999, ColumnName = "Todo" });
        Assert.Equal(1, service.SingleImportCalls);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task TodoHeldContinuationHonorsLatestUpwardRealId(bool workspace)
    {
        var (model, _, source) = await CreateWindowModelAsync();
        for (var i = 0; i < 5; i++) await (workspace ? model.MoreWorkspacesCommand : model.MoreBoardsCommand).ExecuteAsync(null);
        if (workspace) model.RememberDestinationWorkspace(290); else model.RememberDestinationBoard(290);
        source.Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        source.HeldKind = workspace;
        var read = (workspace ? model.MoreWorkspacesCommand : model.MoreBoardsCommand).ExecuteAsync(null);
        await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (workspace) model.RememberDestinationWorkspace(10); else model.RememberDestinationBoard(10);
        source.Held.SetResult(); await read.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(10, workspace ? model.VisibleDestinationWorkspaceId : model.VisibleDestinationBoardId);
        Assert.Contains(10, workspace ? model.Workspaces.Select(row => row.Id) : model.Boards.Select(row => row.Id));
        Assert.Equal(300, workspace ? model.Workspaces.Count : model.Boards.Count);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task TodoQueryReplacementRejectsHeldOldRowsAndKeepsSelectedScalar(bool workspace)
    {
        var (model, _, source) = await CreateWindowModelAsync();
        source.Held = new(TaskCreationOptions.RunContinuationsAsynchronously); source.HeldKind = workspace;
        var read = (workspace ? model.MoreWorkspacesCommand : model.MoreBoardsCommand).ExecuteAsync(null);
        await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (workspace) { model.WorkspaceSearch = "Workspace 0888"; await model.SearchWorkspacesCommand.ExecuteAsync(null); }
        else { model.BoardSearch = "Board 0888"; await model.SearchBoardsCommand.ExecuteAsync(null); }
        source.Held.SetResult(); await read.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(888, workspace ? Assert.Single(model.Workspaces).Id : Assert.Single(model.Boards).Id);
        Assert.Equal(1, model.DefaultWorkspace?.Id); Assert.Equal(999, model.DefaultBoard?.Id);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.Forbidden)] [InlineData(false, HttpStatusCode.NotFound)]
    [InlineData(true, HttpStatusCode.ServiceUnavailable)] [InlineData(false, HttpStatusCode.ServiceUnavailable)]
    public async Task TodoDiscoveryDenialRetiresDescendantsButTransientRetainsChoices(bool workspace, HttpStatusCode status)
    {
        var (model, service, source) = await CreateWindowModelAsync();
        source.Failure = new KanbanApiException(status, "Synthetic failure"); source.FailedKind = workspace;
        await (workspace ? model.MoreWorkspacesCommand : model.MoreBoardsCommand).ExecuteAsync(null);
        if (status == HttpStatusCode.ServiceUnavailable)
        {
            Assert.Equal(50, workspace ? model.Workspaces.Count : model.Boards.Count);
            Assert.Equal(999, model.DefaultBoard?.Id);
            Assert.NotEmpty(workspace ? model.WorkspacePages.Error : model.BoardPages.Error);
        }
        else
        {
            Assert.Null(model.DefaultBoard); Assert.Empty(model.Boards); Assert.Empty(model.ColumnOptions);
            if (workspace) { Assert.Null(model.DefaultWorkspace); Assert.Empty(model.Workspaces); }
            await model.AddToKanbanAsync(service.GetCachedTasks()[0], new() { WorkspaceId = 1, BoardId = 999, ColumnName = "Todo" });
            Assert.Equal(0, service.SingleImportCalls);
        }
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task TodoOwnerLossDuringHeldDiscoveryRetiresOnlyOldDestinationPresentation(bool workspace)
    {
        var (model, service, source) = await CreateWindowModelAsync();
        source.Held = new(TaskCreationOptions.RunContinuationsAsynchronously); source.HeldKind = workspace;
        var read = (workspace ? model.MoreWorkspacesCommand : model.MoreBoardsCommand).ExecuteAsync(null);
        await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        service.Generation++;
        source.Held.SetResult(); await read.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(model.Workspaces); Assert.Empty(model.Boards); Assert.Empty(model.ColumnOptions);
        Assert.Null(model.DefaultWorkspace); Assert.Null(model.DefaultBoard);
        Assert.Single(service.GetCachedTasks()); // Durable provider cache is not a destination owner.
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task TodoOwnerLossDuringHeldSameQueryRefreshRetiresOldDestinationPresentation(bool workspace)
    {
        var (model, service, source) = await CreateWindowModelAsync();
        if (workspace) model.RememberDestinationWorkspace(10); else model.RememberDestinationBoard(10);
        source.HoldAnchor = true; source.HeldKind = workspace;
        source.Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = (workspace ? model.SearchWorkspacesCommand : model.SearchBoardsCommand).ExecuteAsync(null);
        await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        service.Generation++;
        source.Held.SetResult(); await read.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(model.Workspaces); Assert.Empty(model.Boards); Assert.Empty(model.ColumnOptions);
        Assert.Null(model.DefaultWorkspace); Assert.Null(model.DefaultBoard);
        Assert.Single(service.GetCachedTasks());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task TodoHeldImportRejectsNewWorkspaceEvenWithIdenticalBoardAndColumnLabels(bool bulk)
    {
        var (model, service, _) = await CreateWindowModelAsync();
        var task = service.GetCachedTasks()[0]; if (bulk) model.UpdateSelection(task, true);
        service.DestinationAdmissionHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = bulk ? model.AddSelectedToKanbanAsync(new() { WorkspaceId = 1, BoardId = 999, ColumnName = "Todo" })
            : model.AddToKanbanAsync(task, new() { WorkspaceId = 1, BoardId = 999, ColumnName = "Todo" });
        await model.LoadBoardsAsync(model.Workspaces[1]);
        service.DestinationAdmissionHeld.SetResult(); await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, service.ImportCalls);
        Assert.Equal(2, model.DefaultWorkspace?.Id);
    }

    private static async Task<(MicrosoftTodoViewModel Model, FakeTodoService Service, TodoWindowSource Source)> CreateWindowModelAsync()
    {
        var service = FakeTodoService.Connected(CreateTask(DateTimeOffset.UtcNow)); service.PagedDestinations = true;
        var source = new TodoWindowSource();
        service.WorkspaceWindowRead = async (query, page, anchor, before) =>
            (await source.ReadAsync(true, query, page, anchor, before)).Map(id => new WorkspaceDto { Id = id, Name = $"Workspace {id:0000}" });
        service.BoardWindowRead = async (workspace, query, page, anchor, before) =>
            (await source.ReadAsync(false, query, page, anchor, before)).Map(id => new BoardSummaryDto(id, workspace, $"Board {id:0000}", "", default, null, 0));
        service.WorkspaceLookup = id => Task.FromResult<WorkspaceDto?>(new() { Id = id, Name = $"Workspace {id:0000}" });
        service.BoardLookup = (workspace, id) => Task.FromResult<BoardMetadataDto?>(new(id, workspace, $"Board {id:0000}", "", default, null));
        service.ColumnPageRead = (_, board, _, _, _, _) => Task.FromResult(new PageDto<ConfiguredColumnDto>([new(1, board, "Todo", 0)], null, "v1", 1));
        service.ColumnSelectionRead = (_, board, _) => Task.FromResult(new ConfiguredColumnSelectionDto(new(1, board, "Todo", 0), "Todo", "v1", new(1, board, "Todo", 0)));
        service.ColumnIdRead = (_, board, id) => Task.FromResult(new ConfiguredColumnSelectionDto(new(id, board, "Todo", 0), "Todo", "v1", new(1, board, "Todo", 0)));
        var settings = new FakeSettingsService(); settings.Set("MicrosoftTodoSyncOnStartup", false); settings.Set("MicrosoftTodoDefaultBoardId", 999);
        var model = new MicrosoftTodoViewModel(service, new FakeWorkspaceSelectionService(), settings);
        await model.LoadedCommand.ExecuteAsync(null);
        return (model, service, source);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task TodoRevisionRecoveryUsesOneLatestRealIdPageWithoutLoop(bool workspace)
    {
        var (model, _, source) = await CreateWindowModelAsync();
        if (workspace) model.RememberDestinationWorkspace(40); else model.RememberDestinationBoard(40);
        source.ChangeNextContinuation = workspace;
        var before = source.Reads.Count;
        await (workspace ? model.MoreWorkspacesCommand : model.MoreBoardsCommand).ExecuteAsync(null);
        Assert.Equal(2, source.Reads.Count - before);
        Assert.Equal(40, source.Reads[^1].Anchor);
        Assert.True(model.DestinationDiscoveryReady);
        Assert.Equal("v2", workspace ? model.WorkspacePages.CollectionVersion : model.BoardPages.CollectionVersion);
        Assert.Equal(50, workspace ? model.Workspaces.Count : model.Boards.Count);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task TodoHeldRevisionRecoveryVetoKeepsWriteGateUntilAcceptedRefresh(bool workspace)
    {
        var (model, service, source) = await CreateWindowModelAsync();
        if (workspace) model.RememberDestinationWorkspace(40); else model.RememberDestinationBoard(40);
        source.ChangeNextContinuation = workspace;
        source.HoldAnchor = true; source.HeldKind = workspace;
        source.Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = (workspace ? model.MoreWorkspacesCommand : model.MoreBoardsCommand).ExecuteAsync(null);
        await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (workspace) model.RememberDestinationWorkspace(10); else model.RememberDestinationBoard(10);
        source.Held.SetResult(); await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(model.DestinationDiscoveryReady);
        Assert.True(workspace ? model.WorkspacePages.RequiresRefresh : model.BoardPages.RequiresRefresh);
        Assert.Equal("v1", workspace ? model.WorkspacePages.CollectionVersion : model.BoardPages.CollectionVersion);
        await model.AddToKanbanAsync(service.GetCachedTasks()[0], new() { WorkspaceId = 1, BoardId = 999, ColumnName = "Todo" });
        Assert.Equal(0, service.SingleImportCalls);
        await (workspace ? model.SearchWorkspacesCommand : model.SearchBoardsCommand).ExecuteAsync(null);
        Assert.True(model.DestinationDiscoveryReady);
        Assert.Equal(10, workspace ? model.Workspaces[0].Id : model.Boards[0].Id);
        await model.AddToKanbanAsync(service.GetCachedTasks()[0], new() { WorkspaceId = 1, BoardId = 999, ColumnName = "Todo" });
        Assert.Equal(1, service.SingleImportCalls);
    }

    [Fact]
    public async Task TodoWrongPointBoardIdentityCannotAuthorizeAnOffpageDestination()
    {
        var (model, service, _) = await CreateWindowModelAsync();
        service.BoardLookup = (workspace, _) => Task.FromResult<BoardMetadataDto?>(new(888, workspace, "Board 0999", "", default, null));
        await model.SearchBoardsCommand.ExecuteAsync(null);
        await model.AddToKanbanAsync(service.GetCachedTasks()[0], new() { WorkspaceId = 1, BoardId = 888, ColumnName = "Todo" });
        Assert.Equal(0, service.SingleImportCalls);
        Assert.Equal(999, model.DefaultBoard?.Id);
        Assert.NotEmpty(model.DestinationError);
    }

    private sealed class TodoWindowSource
    {
        public List<(bool Workspace, int? Anchor, int? Before, int Size)> Reads { get; } = [];
        public TaskCompletionSource? Held { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool HeldKind { get; set; }
        public bool FailedKind { get; set; }
        public Exception? Failure { get; set; }
        public bool? ChangeNextContinuation { get; set; }
        public bool HoldAnchor { get; set; }
        public string Version { get; private set; } = "v1";
        public async Task<TodoWindowPage> ReadAsync(bool workspace, string query, PageRequest page, int? anchor, int? before)
        {
            Reads.Add((workspace, anchor, before, page.PageSize));
            if (ChangeNextContinuation == workspace && page.Cursor is not null)
            { ChangeNextContinuation = null; Version = "v2"; throw new KanbanApiException(HttpStatusCode.Conflict, "Changed", "paging_collection_changed"); }
            if (Held is not null && !Entered.Task.IsCompleted && workspace == HeldKind && (HoldAnchor ? anchor.HasValue : page.Cursor is not null))
            { var held = Held; Entered.TrySetResult(); await held.Task; }
            if (Failure is not null && workspace == FailedKind) throw Failure;
            var ids = Enumerable.Range(1, 1000).Where(id => query.Length == 0 || $"{(workspace ? "Workspace" : "Board")} {id:0000}".Contains(query)).ToArray();
            var start = page.Cursor is not null ? int.Parse(page.Cursor) : anchor is int first ? Array.IndexOf(ids, first) : 0;
            var end = before is int last ? Array.IndexOf(ids, last) : Math.Min(ids.Length, start + 50);
            if (before.HasValue) start = Math.Max(0, end - 50);
            if (start < 0 || end < 0) throw new KanbanApiException(HttpStatusCode.NotFound, "Missing");
            var rows = ids.Skip(start).Take(end - start).ToArray();
            var cursor = before.HasValue ? start > 0 ? start.ToString() : null : end < ids.Length ? end.ToString() : null;
            return new(rows, cursor, ids.Length, anchor.HasValue || before.HasValue, Version);
        }
    }
    private sealed record TodoWindowPage(int[] Ids, string? Cursor, int Count, bool Anchored, string Version)
    {
        public PageDto<T> Map<T>(Func<int, T> create) => new(Ids.Select(create).ToArray(), Cursor, Version, Count) { IsAnchoredWindow = Anchored };
    }
    private sealed partial class FakeTodoService
    {
        public Func<string, PageRequest, int?, int?, Task<PageDto<WorkspaceDto>>>? WorkspaceWindowRead { get; set; }
        public Func<int, string, PageRequest, int?, int?, Task<PageDto<BoardSummaryDto>>>? BoardWindowRead { get; set; }
        public Func<int, Task<WorkspaceDto?>>? WorkspaceLookup { get; set; }
        public Func<int, int, Task<BoardMetadataDto?>>? BoardLookup { get; set; }
    }
}
