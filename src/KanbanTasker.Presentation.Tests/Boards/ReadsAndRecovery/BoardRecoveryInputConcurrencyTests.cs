using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Theory]
    [InlineData(400, true)]
    [InlineData(409, true)]
    [InlineData(400, false)]
    [InlineData(409, false)]
    public void GenuineScrollCanRecoverWhileAnotherHealthyColumnIsLoading(int status, bool genuineInput) => RunBoardUiTest(async () =>
    {
        var version = 1;
        var catalogReads = 0;
        var holdDone = false;
        var heldDone = new TaskCompletionSource<PageDto<TaskSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var doneStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = PagedBoardModel(columnRead: _ =>
        {
            catalogReads++;
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>(
                [MoveColumn(1, "Open", 1000), MoveColumn(2, "Done", 1000)], null, $"v{version}", 2));
        }, taskRead: _ =>
        {
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
            var request = Assert.IsType<PageRequest>(TestProxy.CurrentArguments[2]);
            if (holdDone && query.ColumnGroup == "DONE" && request.Cursor is not null)
            {
                doneStarted.TrySetResult();
                return heldDone.Task;
            }
            if (request.Cursor is not null && !request.Cursor.StartsWith($"v{version}:", StringComparison.Ordinal))
                return Task.FromException<PageDto<TaskSummaryDto>>(new KanbanApiException((HttpStatusCode)status,
                    "Invalid continuation", status == 400 ? "paging_cursor_invalid" : "paging_collection_changed"));
            var baseId = query.ColumnGroup == "OPEN" ? 0 : 10000;
            var offset = request.Cursor is not null ? int.Parse(request.Cursor.Split(':')[1])
                : query.AnchorTaskId is { } anchor ? anchor - baseId - 1 : 0;
            var rows = Enumerable.Range(baseId + offset + 1, request.PageSize)
                .Select(id => MoveSummary(query.ColumnGroup == "OPEN" ? "Open" : "Done") with
                { Id = id, Title = $"Card {id}", PositionKey = id * 1024 }).ToArray();
            return Task.FromResult(new PageDto<TaskSummaryDto>(rows, $"v{version}:{offset + rows.Length}", $"v{version}",
                request.Cursor is null ? 1000 : null, IsAnchoredWindow: query.AnchorTaskId.HasValue));
        });
        await model.InitializeAsync();
        version = 2;
        await model.BoardColumns[0].LoadMoreCommand!.ExecuteAsync(true);
        await WaitForAutomaticBoardRecoveryAsync(model);
        Assert.Equal(2, catalogReads);
        Assert.All(model.BoardTaskPages.Columns, column => Assert.Equal("v2", column.Tasks.CollectionVersion));

        holdDone = true;
        var oldDoneRead = model.BoardTaskPages.Columns[1].Tasks.LoadMoreAsync();
        await doneStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(model.BoardTaskPages.Columns[1].Tasks.IsLoading);
        version = 3;
        try
        {
            await model.BoardColumns[0].LoadMoreCommand!.ExecuteAsync(genuineInput ? true : null);
            await WaitForAutomaticBoardRecoveryAsync(model);
            Assert.Equal(genuineInput ? 3 : 2, catalogReads);
            var open = model.BoardTaskPages.Columns[0].Tasks;
            Assert.Equal(!genuineInput, open.RequiresRefresh);
            Assert.Equal(genuineInput ? "v3" : "v2", open.CollectionVersion);
            Assert.InRange(open.Items.Count, 1, 300);
        }
        finally
        {
            heldDone.TrySetResult(new PageDto<TaskSummaryDto>([], null, "v2"));
            await oldDoneRead;
        }
        if (genuineInput)
        {
            Assert.All(model.BoardTaskPages.Columns, column => Assert.Equal("v3", column.Tasks.CollectionVersion));
            Assert.All(model.BoardTaskPages.Columns, column => Assert.False(column.Tasks.HasError));
        }
    });
}
