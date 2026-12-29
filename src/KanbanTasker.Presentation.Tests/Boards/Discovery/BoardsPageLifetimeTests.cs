using System.Runtime.CompilerServices;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardsDiscoveryPagingTests
{
    [Fact]
    public void ManualDisposalCannotReleaseRootCapturedBoardGraphs()
    {
        using var services = PageServices();
        var references = RetirePageModel(services);

        CollectRetiredPageGraphs();

        Assert.True(references.Model.IsAlive);
        Assert.True(references.Board.IsAlive);
        GC.KeepAlive(services);
    }

    [Fact]
    public void PageOwnedScopesReleaseRetiredBoardGraphsWhileApplicationLives()
    {
        using var services = PageServices();
        var references = Enumerable.Range(0, 3)
            .Select(_ => RetireScopedPageModel(services)).ToArray();

        CollectRetiredPageGraphs();

        Assert.All(references, reference =>
        {
            Assert.False(reference.Model.IsAlive);
            Assert.False(reference.Board.IsAlive);
        });
        GC.KeepAlive(services);
    }

    [Fact]
    public void PageScopeDisposalKeepsModelAndDraftAvailableToLateContinuations()
    {
        using var services = PageServices();
        using var scope = services.CreateScope();
        var model = scope.ServiceProvider.GetRequiredService<BoardsViewModel>();
        var board = PopulatePageModel(model);
        var draft = board.CurrentTask;
        draft.Title = "Unsaved editor title";

        scope.Dispose();

        Assert.Same(board, model.CurrentBoard);
        Assert.Same(draft, board.CurrentTask);
        Assert.Equal("Unsaved editor title", draft.Title);
        Assert.Same(board, Assert.Single(model.BoardList));
    }

    [Fact]
    public void BoardsPageResolvesAndDisposesItsOwnScopeWithoutClearingDataContext()
    {
        using var stream = typeof(BoardsDiscoveryPagingTests).Assembly
            .GetManifestResourceStream("WinUi.BoardsView.Source");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();
        var constructor = PageMethodBody(source, "public BoardsView()");
        Assert.Contains("_viewModelScope = App.Current.ServiceHost.Services.CreateScope();", constructor);
        Assert.Contains("this.DataContext = _viewModelScope.ServiceProvider.GetRequiredService<BoardsViewModel>();", constructor);
        Assert.DoesNotContain("Services.GetService<BoardsViewModel>()", constructor);
        Assert.Contains("catch", constructor);
        Assert.Contains("_viewModelScope.Dispose();", constructor);
        Assert.Contains("throw;", constructor);

        var unload = PageMethodBody(source, "private void BoardsView_Unloaded(");
        Assert.True(unload.IndexOf("_viewModelScope.Dispose();", StringComparison.Ordinal)
            > unload.IndexOf("BoardContentHost.Content = null;", StringComparison.Ordinal));
        Assert.Contains("ViewModel.CurrentBoardChanged -= ViewModel_CurrentBoardChanged;", unload);
        Assert.Contains("Interlocked.Increment(ref _boardSelectionVersion);", unload);
        Assert.DoesNotContain("DataContext = null", unload);
        Assert.DoesNotContain("disposable.Dispose()", unload);
    }

    private static ServiceProvider PageServices() => new ServiceCollection()
        .AddTransient<BoardsViewModel>(serviceProvider => Create(out _, out _))
        .BuildServiceProvider();

    [Fact]
    public void RetiredBoardsPageSourceContractFencesLoadedContinuationsAndNewLoads()
    {
        using var stream = typeof(BoardsDiscoveryPagingTests).Assembly
            .GetManifestResourceStream("WinUi.BoardsView.Source");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
        var loaded = PageMethodBody(source, "private async void BoardsView_Loaded(");
        Assert.StartsWith("if (_isUnloaded) return;", loaded.TrimStart());
        Assert.Contains("await Task.Yield();\n\n            if (_isUnloaded) return;", loaded);
        Assert.Contains("await ExecuteLoadedCommandAsync();\n                if (_isUnloaded) return;", loaded);
        Assert.Contains("boardToShow = await ViewModel.NavigateToBoardAsync(_navigationRequest);\n                    if (_isUnloaded) return;", loaded);

        var unloaded = PageMethodBody(source, "private void BoardsView_Unloaded(");
        Assert.StartsWith("_isUnloaded = true;", unloaded.TrimStart());
        var showBoard = PageMethodBody(source, "private void ShowBoard(");
        Assert.StartsWith("if (_isUnloaded) return;", showBoard.TrimStart());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Model, WeakReference Board) RetirePageModel(IServiceProvider services)
    {
        var model = services.GetRequiredService<BoardsViewModel>();
        var board = PopulatePageModel(model);
        var references = (new WeakReference(model), new WeakReference(board));
        model.Dispose();
        return references;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Model, WeakReference Board) RetireScopedPageModel(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var model = scope.ServiceProvider.GetRequiredService<BoardsViewModel>();
        var board = PopulatePageModel(model);
        return (new WeakReference(model), new WeakReference(board));
    }

    private static BoardViewModel PopulatePageModel(BoardsViewModel model)
    {
        var board = new BoardViewModel(new PresentationBoard(new BoardDto { Id = 7, WorkspaceId = 11 }),
            Stub<IBoardServices>(), Stub<IBoardReadService>(), Stub<ITaskServices>(), Stub<ITagServices>());
        board.Board.Tasks.Add(new PresentationTask(new TaskDto { Id = 77, BoardId = 7, Title = "Retained task" }));
        model.BoardList.Add(board);
        model.CurrentBoard = board;
        return board;
    }

    private static void CollectRetiredPageGraphs()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static string PageMethodBody(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing page lifecycle method: {signature}");
        var opening = source.IndexOf('{', start);
        var depth = 0;
        for (var index = opening; index < source.Length; index++)
        {
            if (source[index] == '{')
            {
                depth++;
            }
            if (source[index] == '}' && --depth == 0)
            {
                return source[(opening + 1)..index];
            }
        }
        throw new InvalidOperationException($"Unclosed page lifecycle method: {signature}");
    }
}
