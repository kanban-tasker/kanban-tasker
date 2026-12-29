using System.Collections.ObjectModel;
using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class MicrosoftTodoViewModelTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TaskCompletionCannotPublishAfterAccountReplacement(bool fails)
    {
        var task = CreateTask(DateTimeOffset.UtcNow);
        var service = FakeTodoService.Connected(task);
        var model = CreateViewModel(service);
        await model.LoadedCommand.ExecuteAsync(null);
        var completion = new TaskCompletionSource<RowOpResult<MicrosoftTodoTaskCacheDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.CompletionResult = completion.Task;
        var pending = model.SetTodoCompletedAsync(task, true);
        Assert.Equal(new MicrosoftTodoImportContext(true, new(7, 1)), service.LastImportContext);
        service.Generation++;
        var status = model.StatusText;
        if (fails) completion.SetException(new InvalidOperationException("Old completion"));
        else completion.SetResult(new(CreateTask(DateTimeOffset.UtcNow)) { Success = true });
        Assert.False(await pending);
        Assert.Same(task, Assert.Single(model.Tasks));
        Assert.Equal(status, model.StatusText);
        Assert.False(await model.SetTodoCompletedAsync(task, true));
        Assert.Equal(1, service.CompletionCalls);
    }

    [Fact]
    public async Task OldDestinationCallbacksDoNotClearReplacementSnapshot()
    {
        var service = FakeTodoService.Disconnected();
        service.Workspaces = [new() { Id = 1, Name = "Old" }];
        var model = CreateViewModel(service);
        await model.LoadedCommand.ExecuteAsync(null);
        var workspace = Assert.Single(model.Workspaces);
        var board = Assert.Single(model.Boards);
        service.Generation++;
        service.Workspaces = [new() { Id = 9, Name = "Replacement" }];
        await model.LoadedCommand.ExecuteAsync(null);
        var replacement = Assert.Single(model.Boards);
        await model.LoadBoardsAsync(workspace);
        await model.LoadColumnsAsync(workspace, board);
        Assert.Same(replacement, Assert.Single(model.Boards));
        Assert.Single(model.ColumnOptions);
        await model.LoadBoardsAsync(null);
        Assert.Empty(model.Boards);
        Assert.Empty(model.ColumnOptions);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ImportRetainsDisplayedOwnerAndRejectsLateFeedback(bool bulk, bool fails)
    {
        var task = CreateTask(DateTimeOffset.UtcNow);
        var service = FakeTodoService.Connected(task);
        var model = CreateViewModel(service);
        await model.LoadedCommand.ExecuteAsync(null);
        model.UpdateSelection(task, true);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.ImportCompletion = completion.Task;
        var options = new MicrosoftTodoAddOptions { WorkspaceId = 1, BoardId = 2 };
        var pending = bulk ? model.AddSelectedToKanbanAsync(options) : model.AddToKanbanAsync(task, options);
        Assert.Equal(new MicrosoftTodoImportContext(true, new(7, 1)), service.LastImportContext);
        service.Generation++;
        var previousFeedback = model.StatusText;
        if (fails) completion.SetException(new HttpRequestException("Old request failed"));
        else completion.SetResult();
        await pending;
        Assert.Equal(previousFeedback, model.StatusText);
        Assert.Single(model.SelectedTasks);
        Assert.False(model.IsBusy);
        var settings = (ISettingsService)typeof(MicrosoftTodoViewModel).GetField("_settings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(model)!;
        Assert.Equal(0, settings.Get("MicrosoftTodoDefaultWorkspaceId", 0));
        await model.AddToKanbanAsync(task, options);
        await model.AddSelectedToKanbanAsync(options);
        Assert.Equal(1, service.ImportCalls);
    }

    [Fact]
    public async Task PreviousAccountTaskFromOpenDialogCannotBeAdoptedByNewSnapshot()
    {
        var oldTask = CreateTask(DateTimeOffset.UtcNow);
        var service = FakeTodoService.Connected(oldTask);
        var model = CreateViewModel(service);
        await model.LoadedCommand.ExecuteAsync(null);
        service.Generation++;
        service.ReplacementTasks = [CreateTask(oldTask.LastRefreshedAt)];
        await model.LoadedCommand.ExecuteAsync(null);
        Assert.NotSame(oldTask, Assert.Single(model.Tasks));
        await model.AddToKanbanAsync(oldTask, new() { WorkspaceId = 1, BoardId = 2 });
        Assert.Equal(0, service.ImportCalls);
        await model.AddToKanbanAsync(model.Tasks.Single(), new() { WorkspaceId = 1, BoardId = 2 });
        Assert.Equal(1, service.ImportCalls);
        Assert.Equal(2, service.LastImportContext!.Account!.AuthenticationGeneration);
    }

    [Theory]
    [InlineData("workspace")]
    [InlineData("board")]
    [InlineData("column")]
    public async Task DestinationSnapshotKeepsOriginalOwnerAndRejectsLateReplacement(string phase)
    {
        var service = FakeTodoService.Disconnected(CreateTask(DateTimeOffset.UtcNow));
        service.Workspaces = [new() { Id = 1, Name = "Private workspace" }];
        service.BeforeDestinationRead = (stage, context) =>
        {
            Assert.Equal(new ClientBillingAccountContext(7, 1), context!.Account);
            if (phase == stage) service.Generation++;
        };
        var model = CreateViewModel(service);
        await model.LoadedCommand.ExecuteAsync(null);
        Assert.Empty(model.Workspaces);
        Assert.Empty(model.Boards);
        Assert.Empty(model.ColumnOptions);
        Assert.Empty(model.Tasks);
    }

    [Fact]
    public async Task DisplayedDestinationCannotBeUsedByReplacementSession()
    {
        var service = FakeTodoService.Disconnected();
        service.Workspaces = [new() { Id = 1, Name = "Private workspace" }];
        var model = CreateViewModel(service);
        await model.LoadedCommand.ExecuteAsync(null);
        var workspace = Assert.Single(model.Workspaces);
        var board = Assert.Single(model.Boards);
        service.Generation++;
        service.BeforeDestinationRead = (_, _) => throw new InvalidOperationException("Must reject before querying");
        await model.LoadColumnsAsync(workspace, board);
        await model.LoadBoardsAsync(workspace);
        Assert.Same(board, Assert.Single(model.Boards));
        Assert.Single(model.ColumnOptions);
        Assert.DoesNotContain("Must reject", model.StatusText);
    }

    [Fact]
    public async Task Initialize_DisconnectedWithOwnedCache_ShowsBrowseOnlyTasks()
    {
        var refreshedAt = new DateTimeOffset(2026, 7, 12, 4, 36, 0, TimeSpan.Zero);
        var service = FakeTodoService.Disconnected(CreateTask(refreshedAt));
        var viewModel = CreateViewModel(service);

        await viewModel.LoadedCommand.ExecuteAsync(null);

        Assert.Equal(MicrosoftTodoConnectionPresentationState.ConnectionRequired, viewModel.ConnectionState);
        Assert.Single(viewModel.Tasks);
        Assert.True(viewModel.ShowTaskWorkspace);
        Assert.True(viewModel.ShowConnectionNotice);
        Assert.False(viewModel.ShowImportActions);
        Assert.False(viewModel.CanImport);
        Assert.False(viewModel.FilteredTaskItems.Single().IsImportAvailable);
        Assert.Contains("Showing 1 cached task(s) from", viewModel.ConnectionNoticeMessage);
        Assert.Contains("Connect to refresh or import tasks", viewModel.ConnectionNoticeMessage);
    }

    [Fact]
    public async Task Initialize_DisconnectedWithoutCache_ShowsFocusedConnectState()
    {
        var viewModel = CreateViewModel(FakeTodoService.Disconnected());

        await viewModel.LoadedCommand.ExecuteAsync(null);

        Assert.False(viewModel.ShowTaskWorkspace);
        Assert.True(viewModel.ShowDisconnectedEmptyState);
        Assert.Equal("Connect Microsoft To Do", viewModel.DisconnectedEmptyStateTitle);
    }

    [Fact]
    public async Task Initialize_Connected_EnablesImportSelectionAndRefresh()
    {
        var service = FakeTodoService.Connected(CreateTask(DateTimeOffset.UtcNow));
        var viewModel = CreateViewModel(service);

        await viewModel.LoadedCommand.ExecuteAsync(null);

        Assert.Equal(MicrosoftTodoConnectionPresentationState.Connected, viewModel.ConnectionState);
        Assert.True(viewModel.CanImport);
        Assert.True(viewModel.ShowImportActions);
        Assert.True(viewModel.ShowRefreshButton);
        Assert.True(viewModel.FilteredTaskItems.Single().IsImportAvailable);
        Assert.False(viewModel.ShowConnectionNotice);
    }

    [Fact]
    public async Task Initialize_UnavailableWithCache_RetainsBrowseOnlyTasksAndOffersRetry()
    {
        var service = FakeTodoService.Unavailable(CreateTask(DateTimeOffset.UtcNow));
        var viewModel = CreateViewModel(service);

        await viewModel.LoadedCommand.ExecuteAsync(null);

        Assert.Equal(MicrosoftTodoConnectionPresentationState.ServiceUnavailable, viewModel.ConnectionState);
        Assert.Single(viewModel.Tasks);
        Assert.True(viewModel.ShowRetryButton);
        Assert.False(viewModel.ShowConnectButton);
        Assert.False(viewModel.CanImport);
        Assert.Contains("status could not be verified", viewModel.ConnectionNoticeMessage);
    }

    [Fact]
    public async Task AddToKanban_Disconnected_DoesNotCallImportService()
    {
        var task = CreateTask(DateTimeOffset.UtcNow);
        var service = FakeTodoService.Disconnected(task);
        var viewModel = CreateViewModel(service);
        await viewModel.LoadedCommand.ExecuteAsync(null);

        await viewModel.AddToKanbanAsync(task, new MicrosoftTodoAddOptions { WorkspaceId = 1, BoardId = 2 });

        Assert.Equal(0, service.SingleImportCalls);
    }

    [Fact]
    public async Task Initialize_AccessLockedWithCache_RetainsBrowseOnlyTasks()
    {
        var service = FakeTodoService.Failing(
            new KanbanApiException(
                HttpStatusCode.PaymentRequired,
                "Access locked",
                feature: "workspace_access"),
            CreateTask(DateTimeOffset.UtcNow));
        var viewModel = CreateViewModel(service);

        await viewModel.LoadedCommand.ExecuteAsync(null);

        Assert.Equal(MicrosoftTodoConnectionPresentationState.AccessLocked, viewModel.ConnectionState);
        Assert.True(viewModel.ShowTaskWorkspace);
        Assert.False(viewModel.ShowImportActions);
        Assert.Contains("Workspace access is required", viewModel.ConnectionNoticeMessage);
    }

    [Fact]
    public async Task ServerSignInDeniesImportWithoutAdvertisingHostedUpgrade()
    {
        var service = FakeTodoService.Failing(new KanbanApiException(
            HttpStatusCode.PaymentRequired, "Feature disabled.", feature: "integrations.microsoft_todo"));
        var settings = new FakeSettingsService();
        settings.Set("MicrosoftTodoSyncOnStartup", false);
        var backend = System.Reflection.DispatchProxy.Create<IBackendSessionService, ServerSignInProxy>();
        var viewModel = new MicrosoftTodoViewModel(service, new FakeWorkspaceSelectionService(), settings, backend);

        await viewModel.LoadedCommand.ExecuteAsync(null);

        Assert.Equal(MicrosoftTodoConnectionPresentationState.PlanRequired, viewModel.ConnectionState);
        Assert.DoesNotContain("Personal", viewModel.AccountStatusText);
        Assert.DoesNotContain("Personal", viewModel.ConnectionNoticeTitle);
        Assert.Contains("Your server", viewModel.ConnectionNoticeMessage);
        Assert.False(viewModel.ShowImportActions);
    }

    public class ServerSignInProxy : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) =>
            method?.Name == "get_UsesServerSignIn" ? true : throw new NotSupportedException();
    }

    [Fact]
    public async Task Initialize_FreeTierMicrosoftTodoGate_ShowsPersonalPlanRequired()
    {
        var service = FakeTodoService.Failing(
            new KanbanApiException(
                HttpStatusCode.PaymentRequired,
                "Microsoft To Do integration is included with the Personal plan.",
                feature: "integrations.microsoft_todo"));
        var viewModel = CreateViewModel(service);

        await viewModel.LoadedCommand.ExecuteAsync(null);

        Assert.Equal(MicrosoftTodoConnectionPresentationState.PlanRequired, viewModel.ConnectionState);
        Assert.Equal("Personal plan required", viewModel.AccountStatusText);
        Assert.Equal("Microsoft To Do requires Personal", viewModel.ConnectionNoticeTitle);
        Assert.Contains("included with the Personal plan", viewModel.ConnectionNoticeMessage);
        Assert.DoesNotContain("Workspace access", viewModel.ConnectionNoticeMessage);
        Assert.False(viewModel.ShowImportActions);
    }

    [Fact]
    public async Task Initialize_FreeTierMicrosoftTodoGateWithCache_RetainsBrowseOnlyTasks()
    {
        var service = FakeTodoService.Failing(
            new KanbanApiException(
                HttpStatusCode.PaymentRequired,
                "Microsoft To Do integration is included with the Personal plan.",
                feature: "integrations.microsoft_todo"),
            CreateTask(DateTimeOffset.UtcNow));
        var viewModel = CreateViewModel(service);

        await viewModel.LoadedCommand.ExecuteAsync(null);

        Assert.Equal(MicrosoftTodoConnectionPresentationState.PlanRequired, viewModel.ConnectionState);
        Assert.True(viewModel.ShowTaskWorkspace);
        Assert.False(viewModel.ShowImportActions);
        Assert.Contains("Upgrade to Personal", viewModel.ConnectionNoticeMessage);
        Assert.DoesNotContain("Workspace access", viewModel.ConnectionNoticeMessage);
    }

    [Fact]
    public async Task Recheck_WhenConnectionIsLost_ClearsImportSelection()
    {
        var task = CreateTask(DateTimeOffset.UtcNow);
        var service = FakeTodoService.Connected(task);
        var viewModel = CreateViewModel(service);
        await viewModel.LoadedCommand.ExecuteAsync(null);
        viewModel.UpdateSelection(task, true);
        Assert.Single(viewModel.SelectedTasks);
        service.SetDisconnected();

        await viewModel.LoadedCommand.ExecuteAsync(null);

        Assert.Empty(viewModel.SelectedTasks);
        Assert.False(viewModel.ShowImportActions);
    }

    private static MicrosoftTodoViewModel CreateViewModel(FakeTodoService service)
    {
        var settings = new FakeSettingsService();
        settings.Set("MicrosoftTodoSyncOnStartup", false);
        return new MicrosoftTodoViewModel(service, new FakeWorkspaceSelectionService(), settings);
    }

    private static MicrosoftTodoTaskCacheDto CreateTask(DateTimeOffset refreshedAt) => new()
    {
        AccountName = "todo@example.com",
        ExternalListId = "list-1",
        ExternalListName = "Tasks",
        ExternalTaskId = "task-1",
        Title = "Cached task",
        Body = "Cached body",
        Status = "notStarted",
        Importance = "normal",
        LastRefreshedAt = refreshedAt
    };

    private sealed partial class FakeTodoService : IMicrosoftTodoSyncService, KanbanTasker.Presentation.Services.IClientTodoDestinationReader
    {
        private readonly IReadOnlyList<MicrosoftTodoTaskCacheDto> _tasks;
        private MicrosoftTodoStatusDto? _status;
        private Exception? _statusFailure;

        private FakeTodoService(MicrosoftTodoStatusDto? status, Exception? statusFailure, params MicrosoftTodoTaskCacheDto[] tasks)
        {
            _status = status;
            _statusFailure = statusFailure;
            _tasks = tasks;
        }

        public static FakeTodoService Disconnected(params MicrosoftTodoTaskCacheDto[] tasks) => new(
            new MicrosoftTodoStatusDto
            {
                RequiresMicrosoftSignIn = true,
                Code = "microsoft_todo_connection_required"
            },
            null,
            tasks);

        public static FakeTodoService Connected(params MicrosoftTodoTaskCacheDto[] tasks) => new(
            new MicrosoftTodoStatusDto
            {
                IsAvailable = true,
                IsConnected = true,
                AccountName = "todo@example.com"
            },
            null,
            tasks);

        public static FakeTodoService Unavailable(params MicrosoftTodoTaskCacheDto[] tasks) =>
            new(null, new TimeoutException("Unavailable"), tasks);

        public static FakeTodoService Failing(Exception failure, params MicrosoftTodoTaskCacheDto[] tasks) =>
            new(null, failure, tasks);

        public void SetDisconnected()
        {
            _statusFailure = null;
            _status = new MicrosoftTodoStatusDto
            {
                RequiresMicrosoftSignIn = true,
                Code = "microsoft_todo_connection_required"
            };
        }

        public bool UsesCloudConnection => true;
        public int SingleImportCalls { get; private set; }
        public int ImportCalls { get; private set; }
        public Task ImportCompletion { get; set; } = Task.CompletedTask;
        public Task<RowOpResult<MicrosoftTodoTaskCacheDto>>? CompletionResult { get; set; }
        public int CompletionCalls { get; private set; }
        public MicrosoftTodoImportContext? LastImportContext { get; private set; }
        public IReadOnlyList<MicrosoftTodoTaskCacheDto>? ReplacementTasks { get; set; }
        public string? ConsumeConnectionStatusMessage() => null;
        public Task ConnectAsync() => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<MicrosoftTodoStatusDto> GetConnectionStatusAsync() =>
            _statusFailure == null ? Task.FromResult(_status!) : Task.FromException<MicrosoftTodoStatusDto>(_statusFailure);
        public MicrosoftTodoSyncSummaryDto GetSyncSummary() => new()
        {
            AccountName = _tasks.FirstOrDefault()?.AccountName ?? string.Empty,
            CachedTaskCount = _tasks.Count,
            LastRefreshAt = _tasks.Count == 0 ? null : _tasks.Max(task => task.LastRefreshedAt)
        };
        public Task RefreshAsync() => Task.CompletedTask;
        public long Generation { get; set; } = 1;
        public IReadOnlyList<WorkspaceDto> Workspaces { get; set; } = [];
        public Action<string, MicrosoftTodoImportContext?>? BeforeDestinationRead { get; set; }
        public MicrosoftTodoImportContext CaptureImportContext() => new(true, new(7, Generation));
        public void CommitImportState(MicrosoftTodoImportContext context, Action action)
        {
            if (context.Account?.AuthenticationGeneration != Generation) throw new OperationCanceledException();
            action();
        }
        public Task<IReadOnlyList<WorkspaceDto>> GetImportWorkspacesAsync(MicrosoftTodoImportContext? context = null)
        {
            if (PagedDestinations) throw new InvalidOperationException("Unbounded workspace read");
            BeforeDestinationRead?.Invoke("workspace", context);
            return Task.FromResult(Workspaces);
        }
        public Task<IReadOnlyList<BoardDto>> GetImportBoardsAsync(int workspaceId, MicrosoftTodoImportContext? context = null)
        {
            if (PagedDestinations) throw new InvalidOperationException("Unbounded board read");
            BeforeDestinationRead?.Invoke("board", context);
            return Task.FromResult<IReadOnlyList<BoardDto>>([new() { Id = 2, Name = "Board" }]);
        }
        public Task<IReadOnlyList<string>> GetImportColumnsAsync(int workspaceId, int boardId, MicrosoftTodoImportContext? context = null)
        {
            if (PagedDestinations) throw new InvalidOperationException("Unbounded column read");
            BeforeDestinationRead?.Invoke("column", context);
            return Task.FromResult<IReadOnlyList<string>>(["Todo"]);
        }
        public IReadOnlyList<MicrosoftTodoListCacheDto> GetCachedLists() => [];
        public IReadOnlyList<MicrosoftTodoTaskCacheDto> GetCachedTasks() => ReplacementTasks ?? _tasks;
        public Task<RowOpResult<MicrosoftTodoTaskCacheDto>> SetTodoCompletedAsync(MicrosoftTodoTaskCacheDto todoTask, bool isCompleted, MicrosoftTodoImportContext? context = null)
        {
            CompletionCalls++;
            LastImportContext = context;
            return CompletionResult ?? Task.FromResult(new RowOpResult<MicrosoftTodoTaskCacheDto>(todoTask) { Success = true });
        }
        public async Task<RowOpResult<TaskDto>> CopyToKanbanAsync(MicrosoftTodoTaskCacheDto todoTask, MicrosoftTodoAddOptions options, MicrosoftTodoImportContext? context = null)
        {
            SingleImportCalls++;
            ImportCalls++;
            LastImportContext = context;
            await ImportCompletion;
            return new RowOpResult<TaskDto>(new TaskDto()) { Success = true };
        }
        public async Task<MicrosoftTodoBulkResultDto> AddToKanbanAsync(IReadOnlyList<MicrosoftTodoTaskCacheDto> todoTasks, MicrosoftTodoAddOptions options, MicrosoftTodoImportContext? context = null)
        {
            ImportCalls++;
            LastImportContext = context;
            await ImportCompletion;
            return new MicrosoftTodoBulkResultDto { Succeeded = todoTasks.Count };
        }
    }

    private sealed class FakeSettingsService : ISettingsService
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);
        public event EventHandler<string>? SettingChanged;
        public T Get<T>(string key, T defaultValue) => _values.TryGetValue(key, out var value) && value is T typed ? typed : defaultValue;
        public void Set<T>(string key, T value)
        {
            _values[key] = value;
            SettingChanged?.Invoke(this, key);
        }
    }

    private sealed class FakeWorkspaceSelectionService : IWorkspaceSelectionService
    {
        public event EventHandler? SelectedWorkspaceChanged
        {
            add { }
            remove { }
        }
        public ObservableCollection<WorkspaceDto> Workspaces { get; } = [];
        public WorkspaceDto? SelectedWorkspace => null;
        public int? CurrentWorkspaceId => null;
        public bool IsLoaded => true;
        public bool IsBusy => false;
        public bool IsSignInRequired => false;
        public bool IsAccessEnded => false;
        public string StatusText => string.Empty;
        public string? LastOperationErrorCode => null;
        public Task InitializeAsync(bool force = false) => Task.CompletedTask;
        public Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(bool includeArchived) => Task.FromResult<IReadOnlyList<WorkspaceDto>>(Workspaces);
        public Task SelectWorkspaceAsync(WorkspaceDto? workspace) => Task.CompletedTask;
        public Task<WorkspaceDto?> CreateWorkspaceAsync(string name, string? description) => Task.FromResult<WorkspaceDto?>(null);
        public Task<WorkspaceDto?> UpdateWorkspaceAsync(int workspaceId, string name, string? description) => Task.FromResult<WorkspaceDto?>(null);
        public Task<bool> ArchiveWorkspaceAsync(int workspaceId) => Task.FromResult(false);
        public Task<WorkspaceDto?> RestoreWorkspaceAsync(int workspaceId) => Task.FromResult<WorkspaceDto?>(null);
        public Task<WorkspaceDto?> RenameSelectedWorkspaceAsync(string name, string? description) => Task.FromResult<WorkspaceDto?>(null);
        public Task<bool> ArchiveSelectedWorkspaceAsync() => Task.FromResult(false);
    }
}
