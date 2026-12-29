using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    public interface ICapturedBoardReader : IBoardReadService, IClientLocalBoardReadScopeFactory;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitialBoardCapabilityCannotDispatchForReplacementOwner(bool supportsPages)
    {
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var reader = CreateProxy<ICompleteBoardPages>(method =>
        {
            calls++;
            Assert.Equal(nameof(IClientBoardTaskSession.SupportsBoardTaskPagesAsync), method.Name);
            return pending.Task;
        });
        var model = InitialBoardModel(CreateProxy<IBoardReadService>(_ => throw new InvalidOperationException("Ambient read forbidden.")));
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        var loading = model.InitializeAsync();
        model.ConfigureCloudPaging(reader, 11, new(8, 2), () => true, action => action());
        pending.SetResult(supportsPages);
        await loading;
        Assert.Equal(1, calls);
        Assert.False(model.UsesTaskPages);
        Assert.Empty(model.Board.Tasks);
        Assert.Empty(model.LoadErrorMessage);
    }

    [Fact]
    public async Task TaskMetadataCannotCommitThroughReplacementSessionDelegate()
    {
        var pending = new TaskCompletionSource<TaskMetadataDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = CreateProxy<ICompleteBoardPages>(method =>
        {
            Assert.Equal(nameof(IClientTaskPageReader.ReadTaskMetadataAsync), method.Name);
            Assert.Equal(new ClientBillingAccountContext(7, 1), TestProxy.CurrentArguments!.Last());
            return pending.Task;
        });
        var model = InitialBoardModel(CreateProxy<IBoardReadService>());
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        var loading = model.EnsureCompleteTaskAsync(77);
        var replacementCommits = 0;
        model.ConfigureCloudPaging(reader, 11, new(8, 2), () => true, action => { replacementCommits++; action(); });
        pending.SetResult(new() { Id = 77, BoardId = 7, Description = "Old-account private content" });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loading);
        Assert.Equal(0, replacementCommits);
        Assert.Empty(model.Board.Tasks);
    }

    [Fact]
    public async Task InitialLegacyConfigurationCannotContinueIntoReplacementAccount()
    {
        var pending = new TaskCompletionSource<BoardEditorConfiguration>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var reader = CreateProxy<ICompleteBoardPages>(method =>
        {
            calls++;
            return method.Name switch
            {
                nameof(IClientBoardTaskSession.SupportsBoardTaskPagesAsync) => Task.FromResult(false),
                nameof(IClientBoardTaskSession.ReadLegacyBoardConfigurationAsync) => pending.Task,
                _ => throw new InvalidOperationException("Tasks must not dispatch after the owner changes.")
            };
        });
        var model = InitialBoardModel(CreateProxy<IBoardReadService>(_ => throw new InvalidOperationException("Ambient read forbidden.")));
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => true, action => action());
        var loading = model.InitializeAsync();
        model.ConfigureCloudPaging(reader, 11, new(8, 2), () => true, action => action());
        pending.SetResult(new([], []));
        await loading;
        Assert.Equal(2, calls);
        Assert.Empty(model.Board.Tasks);
        Assert.Empty(model.LoadErrorMessage);
    }

    [Fact]
    public async Task InitialLegacyBoardUsesPinnedConfigurationAndTaskReader()
    {
        var account = new ClientBillingAccountContext(7, 1);
        var calls = new List<string>();
        var reader = CreateProxy<ICompleteBoardPages>(method =>
        {
            calls.Add(method.Name);
            Assert.Equal(account, TestProxy.CurrentArguments!.Last());
            return method.Name switch
            {
                nameof(IClientBoardTaskSession.SupportsBoardTaskPagesAsync) => Task.FromResult(false),
                nameof(IClientBoardTaskSession.ReadLegacyBoardConfigurationAsync) => Task.FromResult(new BoardEditorConfiguration(
                    [new() { Id = 1, BoardId = 7, ColumnName = "Open" }], [new() { Id = 2, WorkspaceId = 11, Name = "Owner" }])),
                nameof(IClientBoardTaskSession.ReadLegacyBoardTasksAsync) => Task.FromResult<IReadOnlyList<TaskDto>>(
                    [new() { Id = 77, BoardId = 7, Title = "Complete", Description = "Full notes", Category = "Open" }]),
                _ => throw new InvalidOperationException(method.Name)
            };
        });
        var model = InitialBoardModel(CreateProxy<IBoardReadService>(_ => throw new InvalidOperationException("Ambient read forbidden.")));
        model.ConfigureCloudPaging(reader, 11, account, () => true, action => action());
        await model.InitializeAsync();
        Assert.Equal(3, calls.Count);
        Assert.Equal("Full notes", Assert.Single(model.Board.Tasks).Description);
        Assert.Empty(model.LoadErrorMessage);
    }

    [Fact]
    public async Task InitialLocalReadCapturesWorkspaceBeforeQueueAndDiscardsAfterModeSwitch()
    {
        var cloud = false;
        var pending = new TaskCompletionSource<IReadOnlyList<TaskDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var local = CreateProxy<IBoardReadService>(method =>
        {
            calls++;
            return method.Name switch
            {
                nameof(IBoardReadService.GetColumnsAsync) => Task.FromResult<IReadOnlyList<ColumnDto>>([]),
                nameof(IBoardReadService.GetTagsAsync) => Task.FromResult<IReadOnlyList<TaskTagDto>>([]),
                nameof(IBoardReadService.SearchTasksAsync) => pending.Task,
                _ => throw new InvalidOperationException()
            };
        });
        var factory = CreateProxy<ICapturedBoardReader>(method =>
        {
            Assert.Equal(nameof(IClientLocalBoardReadScopeFactory.CaptureLocalWorkspace), method.Name);
            Assert.Equal(11, TestProxy.CurrentArguments![0]);
            return local;
        });
        var mode = CreateProxy<IWorkspaceDataModeService>(method => method.Name == "get_IsCloudMode" ? cloud : DefaultValue(method.ReturnType));
        var model = InitialBoardModel(factory, mode);
        var loading = model.InitializeAsync();
        Assert.Equal(3, calls);
        cloud = true;
        pending.SetResult([new() { Id = 77, BoardId = 7, Title = "Do not publish" }]);
        await loading;
        Assert.Empty(model.Board.Tasks);
        Assert.Empty(model.LoadErrorMessage);
    }

    [Fact]
    public async Task InitialBoardSummaryCannotPublishAfterLocalModeChanges()
    {
        var cloud = false;
        var pending = new TaskCompletionSource<BoardDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var mode = CreateProxy<IWorkspaceDataModeService>(method => method.Name == "get_IsCloudMode" ? cloud : DefaultValue(method.ReturnType));
        var model = new BoardViewModel(SummaryBoard(), CreateProxy<IBoardServices>(),
            CreateProxy<IBoardReadService>(_ => throw new InvalidOperationException("No fallback dispatch expected.")),
            CreateProxy<ITaskServices>(), CreateProxy<ITagServices>(), dataModeService: mode);
        model.ConfigureSummaryDetails(_ => pending.Task, action => action());
        var loading = model.InitializeAsync();
        cloud = true;
        pending.SetResult(new() { Id = 7, WorkspaceId = 11, Notes = "Old owner" });
        await loading;
        Assert.False(model.Board.HasCompleteDetails);
        Assert.Empty(model.LoadErrorMessage);
    }

    private static BoardViewModel InitialBoardModel(IBoardReadService reader, IWorkspaceDataModeService? mode = null) =>
        new(new PresentationBoard(new BoardDto { Id = 7, WorkspaceId = 11 }), CreateProxy<IBoardServices>(), reader,
            CreateProxy<ITaskServices>(), CreateProxy<ITagServices>(), dataModeService: mode);
}
