using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ActualBoardDestinationReaderForwardsThousandRowSeeksWithoutMutations(bool copyToList)
    {
        var backwardReads = 0;
        var issuedCursors = new Dictionary<string, int?>();
        var model = PagedBoardModel(method =>
        {
            Assert.Equal(copyToList ? nameof(IClientBoardDestinationSession.ReadCopyListsAsync)
                : nameof(IClientBoardDestinationSession.ReadMoveColumnsAsync), method.Name);
            var args = TestProxy.CurrentArguments!;
            var page = Assert.IsType<PageRequest>(args[copyToList ? 2 : 3]);
            Assert.Equal(50, page.PageSize);
            Assert.Equal("Destination", args[copyToList ? 1 : 2]);
            var anchor = (int?)args[copyToList ? 5 : 6];
            var before = (int?)args[copyToList ? 6 : 7];
            if (page.Cursor is { } issued)
            {
                Assert.True(issuedCursors.TryGetValue(issued, out var boundAnchor));
                Assert.Equal(boundAnchor, anchor);
            }
            if (before.HasValue) backwardReads++;
            var start = before is { } preceding ? Math.Max(0, preceding - 51)
                : page.Cursor is { } cursor ? int.Parse(cursor) : anchor is { } origin ? origin - 1 : 0;
            var ids = Enumerable.Range(start + 1, Math.Min(50, 1000 - start)).ToArray();
            var next = before.HasValue ? start > 0 ? start.ToString() : null
                : start + ids.Length < 1000 ? (start + ids.Length).ToString() : null;
            if (next is not null && !before.HasValue) issuedCursors[next] = anchor;
            var anchored = anchor.HasValue || before.HasValue;
            if (copyToList)
                return Task.FromResult(new PageDto<TaskListSummaryDto>(ids.Select(id => new TaskListSummaryDto(
                    id, 11, $"Destination {id}", "", "", "", 0, default, null, null, 0, 0)).ToArray(),
                    next, "v1", 1000, IsAnchoredWindow: anchored));
            return Task.FromResult(new PageDto<ConfiguredColumnDto>(ids.Select(id => new ConfiguredColumnDto(
                id, 7, $"Destination {id}", id)).ToArray(), next, "v1", 1000, IsAnchoredWindow: anchored));
        });
        await model.InitializeAsync();
        using var picker = model.OpenDestinationPicker(copyToList)!;
        await picker.SearchAsync(" Destination ");
        Assert.True(picker.TrySelect(picker.Results.Items[0]));
        while (picker.Results.CanLoadMore)
        {
            await picker.LoadMoreAsync();
            Assert.InRange(picker.Results.Items.Count, 1, 300);
        }
        Assert.Equal(1000, picker.Results.Items[^1].Id);
        Assert.True(picker.CanSelect(picker.SelectedChoice!));
        await picker.LoadPreviousAsync();
        while (picker.Results.CanLoadMore) await picker.LoadMoreAsync();
        Assert.Equal(1000, picker.Results.Items[^1].Id);
        while (picker.Results.CanLoadPrevious) await picker.LoadPreviousAsync();
        Assert.Equal(1, picker.Results.Items[0].Id);
        Assert.True(backwardReads > 0);
        await picker.LoadBeginningAsync();
        Assert.Equal(50, picker.Results.Items.Count);
    }

    [Fact]
    public async Task LostCopyResponseRequiresAcknowledgmentAndNeverAutomaticallyReplays()
    {
        var calls = 0;
        var model = PagedBoardModel(method => method.Name switch
        {
            nameof(IClientBoardDestinationSession.ReadCopyListsAsync) => Task.FromResult(new PageDto<TaskListSummaryDto>(
                [new(3, 11, "Selected list", "", "", "", 0, default, null, null, 0, 0)], null, "v1", 1)),
            nameof(IClientBoardDestinationSession.CopyTaskToListAsync) => Copy(),
            _ => throw new InvalidOperationException(method.Name)
        });
        Task<TaskListItemDto> Copy() { calls++; return Task.FromException<TaskListItemDto>(new HttpRequestException("lost")); }
        await model.InitializeAsync();
        using var picker = model.OpenDestinationPicker(true)!;
        await picker.SearchAsync("");
        var choice = Assert.Single(picker.Results.Items);
        await model.ApplyDestinationAsync(picker, choice, 77, true);
        await model.ApplyDestinationAsync(picker, choice, 77, true);
        Assert.True(model.CopyResultUnknown);
        Assert.Equal(1, calls);
        model.AcknowledgeCopyResult(picker);
        Assert.False(model.CopyResultUnknown);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task LateCopyFailureCannotSetReplacementAccountLatchOrStatus()
    {
        var pending = new TaskCompletionSource<TaskListItemDto>();
        var model = PagedBoardModel(method => method.Name switch
        {
            nameof(IClientBoardDestinationSession.ReadCopyListsAsync) => Task.FromResult(new PageDto<TaskListSummaryDto>(
                [new(3, 11, "Old list", "", "", "", 0, default, null, null, 0, 0)], null, "v1", 1)),
            nameof(IClientBoardDestinationSession.CopyTaskToListAsync) => pending.Task,
            _ => throw new InvalidOperationException(method.Name)
        });
        await model.InitializeAsync();
        using var picker = model.OpenDestinationPicker(true)!;
        await picker.SearchAsync("");
        var copy = model.ApplyDestinationAsync(picker, picker.Results.Items[0], 77, true);
        model.ConfigureCloudPaging(CreateProxy<ICompleteBoardPages>(_ => throw new InvalidOperationException()),
            22, new(8, 2), () => true, action => action());
        var message = model.TaskNavigationStatusMessage;
        pending.SetException(new HttpRequestException("old lost response"));
        await copy;
        model.AcknowledgeCopyResult(picker);
        Assert.False(model.CopyResultUnknown);
        Assert.Equal(message, model.TaskNavigationStatusMessage);
    }

    [Fact]
    public async Task UnloadedDestinationValidatesWithOneAnchoredReadBeforeMutation()
    {
        var catalogReads = 0;
        var anchoredReads = 0;
        var moves = 0;
        var proofs = 0;
        var catalogReadsAtMutation = 0;
        var model = PagedBoardModel(method => method.Name switch
        {
            nameof(IClientBoardDestinationSession.ReadMoveColumnsAsync) => Task.FromResult(new PageDto<ConfiguredColumnDto>(
                [new(80, 7, "Far destination", 80)], null, "v1", 250)),
            nameof(IClientBoardTaskSession.MoveOwnedTaskAsync) => Move(),
            _ => throw new InvalidOperationException(method.Name)
        }, columnRead: method =>
        {
            if (method.Name == nameof(IClientBoardAnchorPageReader.ReadAnchoredBoardColumnsPageAsync))
            {
                anchoredReads++;
                return Task.FromResult(new PageDto<BoardColumnSummaryDto>(
                    [new(80, 7, "Far destination", "FAR DESTINATION", 80, 0, 260, "", false, false, false, 0) { DefaultCategory = "Open" }], null, "v1", 250, IsAnchoredWindow: true));
            }
            catalogReads++;
            return Task.FromResult(new PageDto<BoardColumnSummaryDto>(
                [new(1, 7, "Open", "OPEN", 0, 0, 260, "", false, false, false, 1) { DefaultCategory = "Open" }], "more-columns", "v1", 250));
        }, taskRead: _ =>
        {
            var query = Assert.IsType<TaskSearchOptions>(TestProxy.CurrentArguments![1]);
            var page = Assert.IsType<PageRequest>(TestProxy.CurrentArguments[2]);
            if (query.ColumnGroup == "FAR DESTINATION")
            {
                Assert.Equal(3, page.PageSize);
                proofs++;
                return Task.FromResult(new PageDto<TaskSummaryDto>([], null, "v1", 0));
            }
            return Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Open")], null, "v1", 1));
        });
        Task<MoveTaskResultDto> Move()
        {
            catalogReadsAtMutation = catalogReads;
            moves++;
            var request = Assert.IsType<MoveTaskRequestDto>(TestProxy.CurrentArguments![3]);
            return Task.FromResult(new MoveTaskResultDto
            {
                Task = new TaskDto { Id = 77, BoardId = 7, Category = "Far destination" },
                ClientMoveId = request.ClientMoveId
            });
        }
        await model.InitializeAsync();
        using var picker = model.OpenDestinationPicker(false)!;
        await picker.SearchAsync("Far");
        await model.ApplyDestinationAsync(picker, picker.Results.Items[0], 77, false);
        Assert.Equal(1, anchoredReads);
        Assert.Equal(1, moves);
        Assert.Equal(1, proofs);
        // The off-window destination cannot be projected into retained headers,
        // so read-only recovery may already have started. Validation must not
        // enumerate the catalog before dispatching the one authorized mutation.
        Assert.Equal(1, catalogReadsAtMutation);
    }
}
