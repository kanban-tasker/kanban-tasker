using System.Reflection;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardsDiscoveryPagingTests
{
    [Fact]
    public async Task ScopedPagedBoardsAndCardsCollectAfterEvictionAndCanceledReadsFinish()
    {
        using var services = PageServices();
        var references = await RetirePagedBoardsAsync(services);
        Assert.Equal(803, references.Length);

        await CollectRetiredPagedGraphsAsync(references);

        Assert.All(references, reference => Assert.False(reference.IsAlive));
        GC.KeepAlive(services);
    }

    private static async Task CollectRetiredPagedGraphsAsync(IReadOnlyList<WeakReference> references)
    {
        // Async read completion may resume this test before its last worker stack
        // unwinds. Give those callbacks bounded settling time, not weaker bounds.
        for (var attempt = 0; attempt < 10; attempt++)
        {
            await Task.Delay(25);
            CollectRetiredPageGraphs();
            if (references.All(reference => !reference.IsAlive)) return;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference[]> RetirePagedBoardsAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var model = scope.ServiceProvider.GetRequiredService<BoardsViewModel>();
        await ((IAsyncRelayCommand)model.LoadedCommand).ExecuteAsync(null);
        var references = new List<WeakReference> { new(model) };
        var pending = new List<(BoardViewModel Board, RetirementPageSource Source, Task Read)>();

        model.BoardList.Clear();
        foreach (var id in new[] { 7, 8 })
        {
            var board = CreateRetirementBoard(id, out var source);
            await board.InitializeAsync();
            Assert.True(board.UsesTaskPages, board.LoadErrorMessage);
            Assert.False(board.HasBoardPagingError, board.BoardPagingError + string.Join(",", source.Calls));

            foreach (var column in board.BoardColumns)
            {
                await column.LoadMoreCommand!.ExecuteAsync(null);
                Assert.Equal(100, column.Cards.Count);
                Assert.Equal(Enumerable.Range(column.Id * 1000, 100).Select(taskId => taskId.ToString()),
                    column.Cards.Select(card => card.Id));
                references.AddRange(column.Cards.Select(card => new WeakReference(card)));
            }

            Assert.Equal(2, board.BoardTaskPages.Columns.Count);
            Assert.Equal(200, board.TaskDetails.Count);
            references.AddRange(board.Board.Tasks.Select(task => new WeakReference(task)));
            references.Add(new(board));
            model.BoardList.Add(board);
            var firstColumn = board.BoardColumns[0];
            pending.Add((board, source, firstColumn.LoadMoreCommand!.ExecuteAsync(null)));
            Assert.False(pending[^1].Read.IsCompleted);
        }

        model.CurrentBoard = null;
        foreach (var (board, _, _) in pending)
        {
            board.CancelPagedReads();
        }

        model.BoardPages.Reset((_, _) => Task.FromResult(new PageDto<BoardSummaryDto>(
            [Summary(9)], null, "retired", 1)), () => true, () => null);
        await model.LoadMoreBoardsCommand.ExecuteAsync(null);
        Assert.Equal(9, Assert.Single(model.BoardList).Board.ID);
        scope.Dispose();

        foreach (var (board, source, read) in pending)
        {
            Assert.True(source.HeldToken.IsCancellationRequested);
            source.Held.SetResult(source.Page(1, 100));
            await read;
            Assert.Equal(100, board.BoardColumns[0].Cards.Count);
            Assert.DoesNotContain(board.Board.Tasks, task => task.ID == 1100);
            Assert.All(board.BoardTaskPages.Columns, column =>
                Assert.InRange(column.Tasks.Items.Count, 0, 300));
        }

        return references.ToArray();
    }

    private static BoardViewModel CreateRetirementBoard(int id, out RetirementPageSource source)
    {
        var reader = DispatchProxy.Create<BoardViewModelStepTests.ICompleteBoardPages, RetirementPageSource>();
        source = (RetirementPageSource)(object)reader;
        source.BoardId = id;
        var board = new BoardViewModel(new PresentationBoard(new BoardDto { Id = id, WorkspaceId = 11 }),
            Stub<IBoardServices>(), Stub<IBoardReadService>(), Stub<ITaskServices>(), Stub<ITagServices>());
        board.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        return board;
    }

    public class RetirementPageSource : DispatchProxy
    {
        public int BoardId;
        public List<string> Calls { get; } = [];
        public CancellationToken HeldToken;
        public TaskCompletionSource<PageDto<TaskSummaryDto>> Held { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public PageDto<TaskSummaryDto> Page(int column, int offset) => new(
            Enumerable.Range(column * 1000 + offset, 50).Select(id => new TaskSummaryDto(
                id, BoardId, $"Task {id}", "Preview", column == 1 ? "Open" : "Done", id,
                "High", "", false, false, null, null, null, null, null, null, null,
                0, 0, 0, 0, "None", "", 1, "", null, [])).ToArray(),
            offset < 100 ? (offset + 50).ToString() : null, "v1", 150);

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(method);
            Calls.Add(method.Name);

            switch (method.Name)
            {
                case "SupportsBoardTaskPagesAsync":
                    return Task.FromResult(true);

                case "ReadEditorConfigurationAsync":
                    return Task.FromResult(new BoardEditorConfiguration(
                        [new ColumnDto { Id = 1, BoardId = BoardId, ColumnName = "Open" },
                         new ColumnDto { Id = 2, BoardId = BoardId, ColumnName = "Done" }], []));

                case "ReadBoardColumnsPageAsync":
                case "ReadAnchoredBoardColumnsPageAsync":
                    return Task.FromResult(new PageDto<BoardColumnSummaryDto>(
                        [new(1, BoardId, "Open", "OPEN", 0, 0, 260, "", false, false, false, 150) { DefaultCategory = "Open" },
                         new(2, BoardId, "Done", "DONE", 1, 0, 260, "", false, false, false, 150) { DefaultCategory = "Open" }],
                        null, "v1", 2, IsAnchoredWindow: method.Name == "ReadAnchoredBoardColumnsPageAsync"));

                case "ReadTasksPageAsync":
                    return ReadTasksPage(args);

                default:
                    throw new InvalidOperationException($"Unexpected retirement-fixture read: {method.Name}");
            }
        }

        private Task<PageDto<TaskSummaryDto>> ReadTasksPage(object?[]? args)
        {
            var query = (TaskSearchOptions)args![1]!;
            var request = (PageRequest)args[2]!;
            var offset = request.Cursor is null ? 0 : int.Parse(request.Cursor);

            if (offset == 100)
            {
                HeldToken = (CancellationToken)args[3]!;
                return Held.Task;
            }

            return Task.FromResult(Page(query.ColumnGroup == "OPEN" ? 1 : 2, offset));
        }
    }
}
