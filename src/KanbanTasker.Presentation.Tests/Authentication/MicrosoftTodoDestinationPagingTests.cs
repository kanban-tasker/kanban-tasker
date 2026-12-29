using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class MicrosoftTodoViewModelTests
{
    [Fact]
    public async Task ImportDestinationsLoadIncrementallyWithAuthoritativeSearchAndCounts()
    {
        var service = FakeTodoService.Connected();
        service.PagedDestinations = true;
        var model = CreateViewModel(service);
        await model.LoadedCommand.ExecuteAsync(null);
        Assert.True(model.UsesDestinationPaging);
        Assert.Single(model.Workspaces);
        Assert.Single(model.Boards);
        Assert.Single(model.ColumnOptions);
        Assert.Equal(200, model.WorkspacePages.TotalCount);
        Assert.Equal(200, model.BoardPages.TotalCount);
        Assert.Equal(200, model.DestinationColumns.Window.TotalCount);
        Assert.Equal(1, service.WorkspaceReads);
        await model.MoreWorkspacesCommand.ExecuteAsync(null);
        Assert.Equal(2, model.Workspaces.Count);
        Assert.Equal(2, service.WorkspaceReads);
        model.WorkspaceSearch = "Beyond first page";
        await model.SearchWorkspacesCommand.ExecuteAsync(null);
        Assert.Equal("Beyond first page", service.WorkspaceQuery);
        Assert.Equal(3, service.WorkspaceReads);
        Assert.Single(model.Workspaces);
        Assert.NotNull(model.DefaultBoard);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.PaymentRequired)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task DeniedWorkspaceContinuationClearsAllImportDestinations(HttpStatusCode status)
    {
        var service = FakeTodoService.Connected();
        service.PagedDestinations = true;
        var model = CreateViewModel(service);
        await model.LoadedCommand.ExecuteAsync(null);
        service.WorkspacePageOverride = _ => Task.FromException<PageDto<WorkspaceDto>>(new KanbanApiException(status, "Denied"));
        await model.MoreWorkspacesCommand.ExecuteAsync(null);
        Assert.Empty(model.Workspaces);
        Assert.Empty(model.Boards);
        Assert.Empty(model.ColumnOptions);
        Assert.Null(model.DefaultWorkspace);
        Assert.Null(model.DefaultBoard);
    }

    [Fact]
    public async Task LateBoardPageCannotReplaceNewWorkspaceDestinations()
    {
        var service = FakeTodoService.Connected();
        service.PagedDestinations = true;
        var model = CreateViewModel(service);
        await model.LoadedCommand.ExecuteAsync(null);
        await model.MoreWorkspacesCommand.ExecuteAsync(null);
        var delayed = new TaskCompletionSource<PageDto<BoardSummaryDto>>();
        service.BoardPageOverride = workspace => workspace == 1 ? delayed.Task : Task.FromResult(
            new PageDto<BoardSummaryDto>([new(9, 9, "Replacement", "", default, null, 0)], null, "v9", 1));
        var old = model.LoadBoardsAsync(model.Workspaces[0]);
        await model.LoadBoardsAsync(model.Workspaces[1]);
        delayed.SetResult(new([new(2, 1, "Old", "", default, null, 0)], null, "v1", 1));
        await old;
        Assert.Equal(9, Assert.Single(model.Boards).Id);
    }

    [Fact]
    public async Task AccountChangeWhileCapabilitiesFailClearsPriorImportCache()
    {
        var service = FakeTodoService.Connected(CreateTask(DateTimeOffset.UtcNow));
        service.PagedDestinations = true;
        var model = CreateViewModel(service);
        await model.LoadedCommand.ExecuteAsync(null);
        Assert.Single(model.Tasks);
        service.Generation++;
        service.CapabilityFailure = new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Unavailable");
        await model.LoadedCommand.ExecuteAsync(null);
        Assert.Empty(model.Tasks);
        Assert.Empty(model.Workspaces);
        Assert.Empty(model.Boards);
        Assert.Empty(model.ColumnOptions);
        Assert.NotEmpty(model.DestinationError);
    }

    [Fact]
    public async Task DeniedDestinationCannotFallThroughToImplicitImportDefaults()
    {
        var task = CreateTask(DateTimeOffset.UtcNow);
        var service = FakeTodoService.Connected(task);
        service.PagedDestinations = true;
        var model = CreateViewModel(service);
        await model.LoadedCommand.ExecuteAsync(null);
        service.WorkspacePageOverride = _ => Task.FromException<PageDto<WorkspaceDto>>(new KanbanApiException(HttpStatusCode.Forbidden, "Denied"));
        await model.MoreWorkspacesCommand.ExecuteAsync(null);
        await model.AddToKanbanAsync(task, new() { WorkspaceId = 1, BoardId = 2, ColumnName = "Todo" });
        Assert.Equal(0, service.SingleImportCalls);
        Assert.NotEmpty(model.DestinationError);
    }

    [Fact]
    public async Task RemovedPreferredWorkspaceAllowsChoosingAnotherAuthorizedDestination()
    {
        var service = FakeTodoService.Connected();
        service.PagedDestinations = true;
        service.PreferredWorkspaceMissing = true;
        var settings = new FakeSettingsService();
        settings.Set("MicrosoftTodoSyncOnStartup", false);
        settings.Set("MicrosoftTodoDefaultWorkspaceId", 999);
        var model = new KanbanTasker.Presentation.ViewModels.MicrosoftTodoViewModel(service, new FakeWorkspaceSelectionService(), settings);
        await model.LoadedCommand.ExecuteAsync(null);
        Assert.Equal(1, model.DefaultWorkspace?.Id);
        Assert.Equal(2, model.DefaultBoard?.Id);
        Assert.Single(model.ColumnOptions);
        Assert.Equal(1, service.WorkspaceReads);
    }

    private sealed partial class FakeTodoService
    {
        public bool PagedDestinations { get; set; }
        public int WorkspaceReads { get; private set; }
        public string WorkspaceQuery { get; private set; } = string.Empty;
        public Exception? CapabilityFailure { get; set; }
        public bool PreferredWorkspaceMissing { get; set; }
        public Func<PageRequest, Task<PageDto<WorkspaceDto>>>? WorkspacePageOverride { get; set; }
        public Func<int, Task<PageDto<BoardSummaryDto>>>? BoardPageOverride { get; set; }
        public Func<int, int, string, PageRequest, int?, int?, Task<PageDto<ConfiguredColumnDto>>>? ColumnPageRead { get; set; }
        public Func<int, int, string?, Task<ConfiguredColumnSelectionDto>>? ColumnSelectionRead { get; set; }
        public Func<int, int, int, Task<ConfiguredColumnSelectionDto>>? ColumnIdRead { get; set; }

        public Task<bool> SupportsDestinationPagingAsync(MicrosoftTodoImportContext owner) => CapabilityFailure is null
            ? Task.FromResult(PagedDestinations) : Task.FromException<bool>(CapabilityFailure);

        public Task<PageDto<WorkspaceDto>> ReadWorkspacesAsync(string query, PageRequest page, MicrosoftTodoImportContext owner, CancellationToken cancellationToken, int? anchorWorkspaceId = null, int? beforeWorkspaceId = null)
        {
            WorkspaceReads++;
            WorkspaceQuery = query;
            if (WorkspaceWindowRead is not null) return WorkspaceWindowRead(query, page, anchorWorkspaceId, beforeWorkspaceId);
            if (WorkspacePageOverride is not null) return WorkspacePageOverride(page);
            var row = new WorkspaceDto { Id = page.Cursor is null ? 1 : 9, Name = page.Cursor is null ? "First" : "Later" };
            return Task.FromResult(new PageDto<WorkspaceDto>([row], page.Cursor is null ? "next" : null, "v1", 200));
        }

        public Task<WorkspaceDto?> ReadWorkspaceAsync(int workspaceId, MicrosoftTodoImportContext owner) =>
            WorkspaceLookup?.Invoke(workspaceId) ?? Task.FromResult<WorkspaceDto?>(PreferredWorkspaceMissing ? null : new() { Id = workspaceId, Name = "Selected" });

        public Task<PageDto<BoardSummaryDto>> ReadBoardsAsync(int workspaceId, string query, PageRequest page, MicrosoftTodoImportContext owner, CancellationToken cancellationToken, int? anchorBoardId = null, int? beforeBoardId = null) =>
            BoardWindowRead?.Invoke(workspaceId, query, page, anchorBoardId, beforeBoardId) ?? BoardPageOverride?.Invoke(workspaceId) ?? Task.FromResult(new PageDto<BoardSummaryDto>(
                [new(2, workspaceId, "Board", "", default, null, 0)], "next", "v1", 200));

        public Task<BoardMetadataDto?> ReadBoardAsync(int workspaceId, int boardId, MicrosoftTodoImportContext owner) =>
            BoardLookup?.Invoke(workspaceId, boardId) ?? Task.FromResult<BoardMetadataDto?>(null);

        public Task<PageDto<ConfiguredColumnDto>> ReadColumnsAsync(int workspaceId, int boardId, string query, PageRequest page,
            MicrosoftTodoImportContext owner, CancellationToken cancellationToken, int? anchorColumnId = null, int? beforeColumnId = null) =>
            ColumnPageRead?.Invoke(workspaceId, boardId, query, page, anchorColumnId, beforeColumnId) ?? Task.FromResult(new PageDto<ConfiguredColumnDto>(
                [new(1, boardId, "Todo", 0)], "next", "v1", 200));

        public Task<ConfiguredColumnSelectionDto> ReadColumnAsync(int workspaceId, int boardId, int columnId,
            MicrosoftTodoImportContext owner, CancellationToken cancellationToken) => ColumnIdRead?.Invoke(workspaceId, boardId, columnId) ?? Task.FromResult(
                new ConfiguredColumnSelectionDto(new(columnId, boardId, "Todo", 0), "Todo", "v1"));

        public Task<ConfiguredColumnSelectionDto> ReadColumnSelectionAsync(int workspaceId, int boardId, string? name,
            MicrosoftTodoImportContext owner, CancellationToken cancellationToken) => ColumnSelectionRead?.Invoke(workspaceId, boardId, name) ?? Task.FromResult(
                new ConfiguredColumnSelectionDto(new(1, boardId, "Todo", 0), "Todo", "v1"));
    }
}
