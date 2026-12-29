using System.Collections.ObjectModel;
using System.Reflection;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class TaskNavigationFeedbackTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetryDoesNotPublishBoardsOrErrorsFromReplacedSession(bool fails)
    {
        var context = new TestContext { Cloud = true };
        var pending = new TaskCompletionSource<IReadOnlyList<BoardDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        context.PendingBoards = pending.Task;
        using var subject = context.Create();
        var retry = ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)subject.RetryLoadCommand).ExecuteAsync(null);
        Assert.Equal(new ClientBillingAccountContext(7, 1), context.ReadOwner);
        context.Generation++;
        if (fails) pending.SetException(new InvalidOperationException("Old account error"));
        else pending.SetResult([new() { Id = 22, Name = "Old private board" }]);
        await retry;
        Assert.Empty(subject.BoardList);
        Assert.Null(subject.CurrentBoard);
        Assert.Empty(subject.StatusText);
    }

    [Fact]
    public async Task Missing_workspace_never_falls_back_to_matching_board_in_current_workspace()
    {
        var context = new TestContext();
        using var subject = context.Create();
        subject.CurrentBoard = context.Board();
        subject.CurrentBoard.IsPaneOpen = true;

        Assert.Null(await subject.NavigateToBoardAsync(new(999, 22, 61, true)));

        Assert.Equal(0, context.BoardReads);
        Assert.Equal(6, context.CurrentWorkspace);
        Assert.False(subject.CurrentBoard.IsPaneOpen);
        Assert.Contains("workspace isn't available", subject.NavigationNotice);
    }

    [Fact]
    public async Task Failed_workspace_selection_never_reads_the_previous_workspaces_boards()
    {
        var context = new TestContext { AllowSelection = false };
        context.Workspaces.Add(new() { Id = 7, Name = "Other" });
        using var subject = context.Create();
        Assert.Null(await subject.NavigateToBoardAsync(new(7, 22, 61, true)));
        Assert.Equal(0, context.BoardReads);
        Assert.True(subject.HasNavigationNotice);
    }

    [Fact]
    public async Task Workspace_change_during_board_read_cannot_open_target_from_previous_context()
    {
        var context = new TestContext { ChangeWorkspaceDuringRead = true };
        using var subject = context.Create();
        Assert.Null(await subject.NavigateToBoardAsync(new(6, 22, 61, true)));
        Assert.True(subject.HasNavigationNotice);
        Assert.False(subject.CurrentBoard?.IsPaneOpen == true);
    }

    [Fact]
    public async Task Missing_task_notice_closes_stale_editor_and_can_be_dismissed_and_shown_again()
    {
        var context = new TestContext();
        using var subject = context.Create();
        var board = Assert.IsType<BoardViewModel>(await subject.NavigateToBoardAsync(new(6, 22, 999, true)));
        await board.OpenPendingTaskAfterLoadAsync();
        Assert.Equal("This task isn't available or you don't have access to it.", board.TaskNavigationStatusMessage);
        Assert.True(board.HasTaskNavigationStatus);
        Assert.False(board.IsPaneOpen);
        board.DismissTaskNavigationNotice();
        Assert.False(board.HasTaskNavigationStatus);
        board.IsPaneOpen = true;
        board.RequestOpenTaskAfterLoad(998, true);
        Assert.False(board.IsPaneOpen);
        await board.OpenPendingTaskAfterLoadAsync();
        Assert.True(board.HasTaskNavigationStatus);
    }

    [Fact]
    public async Task Ordinary_failed_workspace_navigation_preserves_the_existing_editor_without_a_reminder_notice()
    {
        var context = new TestContext();
        using var subject = context.Create();
        var existingBoard = context.Board();
        subject.CurrentBoard = existingBoard;
        existingBoard.IsPaneOpen = true;
        Assert.Null(await subject.NavigateToBoardAsync(new(999, 22, 61, false)));
        Assert.False(subject.HasNavigationNotice);
        Assert.Same(existingBoard, subject.CurrentBoard);
        Assert.True(existingBoard.IsPaneOpen);
    }

    private sealed class TestContext
    {
        public int CurrentWorkspace = 6;
        public int BoardReads;
        public bool Cloud;
        public long Generation = 1;
        public Task<IReadOnlyList<BoardDto>>? PendingBoards;
        public ClientBillingAccountContext? ReadOwner;
        public bool AllowSelection = true;
        public bool ChangeWorkspaceDuringRead;
        public ObservableCollection<WorkspaceDto> Workspaces = [new() { Id = 6, Name = "Current" }];
        private readonly ISettingsService _settings = Proxy<ISettingsService>((method, args) => method.Name == "Get" ? args![1] : null);

        public BoardViewModel Board() => new(new PresentationBoard(new BoardDto { Id = 22, Name = "Current board" }),
            Proxy<IBoardServices>(), Proxy<IBoardReadService>(), Proxy<ITaskServices>(), Proxy<ITagServices>());

        public BoardsViewModel Create()
        {
            var selection = Proxy<IWorkspaceSelectionService>((method, args) => method.Name switch
            {
                "get_CurrentWorkspaceId" => (int?)CurrentWorkspace,
                "get_Workspaces" => Workspaces,
                "get_IsLoaded" => true,
                "InitializeAsync" => Task.CompletedTask,
                "SelectWorkspaceAsync" => Select((WorkspaceDto)args![0]!),
                _ => null,
            });
            var read = Proxy<IBoardReadService>((method, args) =>
            {
                if (method.Name != "GetBoardsAsync") return null;
                BoardReads++;
                ReadOwner = args!.OfType<ClientBillingAccountContext>().FirstOrDefault();
                if (ChangeWorkspaceDuringRead) CurrentWorkspace = 7;
                return PendingBoards ?? Task.FromResult<IReadOnlyList<BoardDto>>([new() { Id = 22, Name = "Current board" }]);
            });
            return new(Proxy<IBoardServices>(), read, Proxy<ITaskServices>(), Proxy<ITagServices>(),
                Proxy<IListServices>(), _settings, Proxy<IBackendAvailabilityService>(), Proxy<IClientBillingService>(),
                selection, Proxy<IWorkspaceDataModeService>((method, _) => method.Name switch
                { "get_CurrentMode" => Cloud ? WorkspaceDataMode.Cloud : WorkspaceDataMode.Local, "get_IsCloudMode" => Cloud, _ => null }), Proxy<INavigationService>(), null!,
                Proxy<ITaskActivityRefreshNotifier>(), Proxy<ILocalWorkspaceDataRefreshNotifier>(), Proxy<IRecentTaskActivityContextStore>(),
                backendSession: Proxy<IBackendSessionService>((method, args) =>
                {
                    if (method.Name == "CommitAccountState")
                    {
                        if ((long)args![1]! != Generation) throw new OperationCanceledException();
                        ((Action)args[2]!)();
                    }
                    return method.Name switch { "GetRememberedUser" => new AuthUserDto { Id = 7 }, "get_AuthenticationGeneration" => Generation, _ => null };
                }));
        }

        private Task Select(WorkspaceDto workspace)
        {
            if (AllowSelection) CurrentWorkspace = workspace.Id;
            return Task.CompletedTask;
        }
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?>? handler = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    private class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?>? Handler;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var result = Handler?.Invoke(method!, args);
            if (result != null) return result;
            var type = method!.ReturnType;
            if (type == typeof(Task)) return Task.CompletedTask;
            return type != typeof(void) && type.IsValueType ? Activator.CreateInstance(type) : null;
        }
    }
}
