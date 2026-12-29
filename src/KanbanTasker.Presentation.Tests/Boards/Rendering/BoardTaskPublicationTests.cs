using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoardTaskPublicationTests
{
    [Fact]
    public async Task HeldPagePublishesOnlyLoadingAndCompletedStates()
    {
        var held = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var board = Create(new Reader(() => held.Task), () => true);
        await board.LoadColumnsAsync();
        var publications = 0;
        board.Changed += (_, _) => publications++;
        var window = Assert.Single(board.Columns).Tasks;
        var read = window.LoadMoreAsync();
        Assert.True(window.IsLoading);
        Assert.Equal(1, publications);
        held.SetResult(new([Row(1)], "next", "v1", 1000));
        await read.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, publications);
        Assert.Single(window.Items);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(409)]
    [InlineData(503)]
    public async Task FailurePublishesOneCompletedStateWithTruthfulAuthority(int status)
    {
        var calls = 0;
        using var board = Create(new Reader(() => ++calls == 1
            ? Task.FromResult(new PageDto<TaskSummaryDto>([Row(1)], "next", "v1", 1000))
            : Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException((HttpStatusCode)status,
                "Unavailable", status == 409 ? "paging_collection_changed" : "unavailable"))), () => true);
        await board.LoadColumnsAsync();
        var window = Assert.Single(board.Columns).Tasks;
        await window.LoadMoreAsync();
        var publications = 0;
        var revisions = 0;
        board.Changed += (_, _) => publications++;
        board.RevisionChanged += (_, _) => revisions++;
        await window.LoadMoreAsync();
        Assert.Equal(2, publications);
        Assert.False(window.IsLoading);
        Assert.Equal(status == 409 ? 1 : 0, revisions);
        Assert.Equal(status == 403, board.IsAccessDenied);
        if (status == 403) Assert.Empty(window.Items);
        else Assert.Single(window.Items);
    }

    [Fact]
    public async Task ReplacedOwnerDoesNotPublishLateCompletion()
    {
        var current = true;
        var held = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var board = Create(new Reader(() => held.Task), () => current);
        await board.LoadColumnsAsync();
        var window = Assert.Single(board.Columns).Tasks;
        var publications = 0;
        board.Changed += (_, _) => publications++;
        var read = window.LoadMoreAsync();
        current = false;
        held.SetResult(new([Row(1)], null, "v1", 1));
        await read.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, publications);
        Assert.Empty(window.Items);
    }

    private static BoardTaskPageCollection Create(Reader reader, Func<bool> owner)
    {
        var board = new BoardTaskPageCollection();
        board.Reset(reader, 4, 7, new(), new(1, 2), owner);
        return board;
    }

    private static TaskSummaryDto Row(int id) => new(id, 7, "Title", "Preview", "Open", 1024,
        "High", "", false, false, null, null, null, null, null, null, null, 0, 0, 0, 0, "None", "", 1, "", null, []);

    private sealed class Reader(Func<Task<PageDto<TaskSummaryDto>>> read) : IClientBoardTaskPageReader
    {
        public Task<PageDto<BoardColumnSummaryDto>> ReadBoardColumnsPageAsync(int workspaceId, int boardId,
            TaskSearchOptions query, PageRequest page, CancellationToken token, ClientBillingAccountContext account) =>
            Task.FromResult(new PageDto<BoardColumnSummaryDto>([new(1, 7, "Open", "OPEN", 0, 0, 260,
                "", false, false, false, 1000) { DefaultCategory = "Open" }], null, "v1", 1));
        public Task<PageDto<TaskSummaryDto>> ReadTasksPageAsync(int workspaceId, TaskSearchOptions query,
            PageRequest page, CancellationToken token, ClientBillingAccountContext account) => read();
        public Task<bool> SupportsTaskPagesAsync(int workspaceId, CancellationToken token, ClientBillingAccountContext account) => Task.FromResult(true);
        public Task<TaskMetadataDto> ReadTaskMetadataAsync(int workspaceId, int taskId, CancellationToken token,
            ClientBillingAccountContext account) => throw new NotSupportedException();
    }
}
