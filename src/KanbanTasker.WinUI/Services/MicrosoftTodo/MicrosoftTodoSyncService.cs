using KanbanTasker.Api.Client;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KanbanTasker.WinUI.Services.Billing;

namespace KanbanTasker.WinUI.Services.MicrosoftTodo;

public sealed partial class MicrosoftTodoSyncService(
    IMicrosoftTodoGraphService graphService,
    IGraphAuthService graphAuthService,
    IBackendSessionService backendSessionService,
    ISettingsService settings,
    IMicrosoftTodoCacheRepository cacheRepository,
    KanbanTasker.DataAccess.Services.EfWorkspaceServices workspaceServices,
    IWorkspaceSelectionService workspaceSelectionService,
    IWorkspaceDataModeService dataModeService,
    ITagRepository tagRepository,
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    KanbanApiClient apiClient,
    IBillingBrowserLauncher browserLauncher,
    IMicrosoftTodoReturnCoordinator returnCoordinator,
    Configuration.ClientEnvironmentOptions clientEnvironment,
    IApiAccessTokenProvider tokenProvider) : IMicrosoftTodoSyncService, KanbanTasker.Presentation.Services.IClientTodoDestinationReader,
    KanbanTasker.Presentation.Services.IClientTodoDestinationWriter
{
    private const string LastMicrosoftAccountSettingKey = "GraphLastAccountName";

    public bool UsesCloudConnection => dataModeService.IsCloudMode;

    public string? ConsumeConnectionStatusMessage() => dataModeService.IsCloudMode
        ? returnCoordinator.ConsumeStatusMessage()
        : null;

    public async Task ConnectAsync()
    {
        if (!dataModeService.IsCloudMode)
        {
            await graphService.GetSignedInAccountAsync();
            return;
        }

        var response = await apiClient.StartMicrosoftTodoConnectAsync(
            clientEnvironment.BuildProtocolUrl("microsoft-todo"),
            "winui");
        if (string.IsNullOrWhiteSpace(response.AuthorizeUrl))
        {
            throw new InvalidOperationException("Microsoft To Do did not return a connection URL.");
        }

        await browserLauncher.LaunchAsync(response.AuthorizeUrl);
    }

    public async Task DisconnectAsync()
    {
        if (dataModeService.IsCloudMode)
        {
            var userProfileId = GetRememberedCloudUserProfileId();
            if (userProfileId == null)
            {
                throw new InvalidOperationException("Sign in to Kanban Tasker before disconnecting Microsoft To Do.");
            }

            await apiClient.DisconnectMicrosoftTodoAsync();
            cacheRepository.Clear(userProfileId: userProfileId);
            return;
        }

        var account = await graphService.GetSignedInAccountAsync() ?? GetRememberedLocalAccount();
        await graphAuthService.SignOutAsync();
        if (!string.IsNullOrWhiteSpace(account))
        {
            cacheRepository.Clear(account);
        }

        settings.Set(LastMicrosoftAccountSettingKey, string.Empty);
    }

    public async Task<MicrosoftTodoStatusDto> GetConnectionStatusAsync()
    {
        if (dataModeService.IsCloudMode)
        {
            return await apiClient.GetMicrosoftTodoStatusAsync();
        }

        var account = await graphService.GetSignedInAccountAsync();
        if (!string.IsNullOrWhiteSpace(account))
        {
            settings.Set(LastMicrosoftAccountSettingKey, account);
            return new MicrosoftTodoStatusDto
            {
                IsAvailable = true,
                IsConnected = true,
                AccountName = account,
                Message = "Microsoft To Do is connected."
            };
        }

        return new MicrosoftTodoStatusDto
        {
            IsAvailable = false,
            RequiresMicrosoftSignIn = true,
            IsConnected = false,
            Code = "microsoft_todo_connection_required",
            Message = "Connect Microsoft To Do to import tasks."
        };
    }

    public MicrosoftTodoSyncSummaryDto GetSyncSummary()
    {
        var cachedTasks = GetCachedTasks();
        var cachedLists = GetCachedLists();
        return new MicrosoftTodoSyncSummaryDto
        {
            AccountName = cachedTasks.FirstOrDefault()?.AccountName ?? cachedLists.FirstOrDefault()?.AccountName ?? string.Empty,
            LastRefreshAt = cachedTasks.Count == 0 ? null : cachedTasks.Max(task => task.LastRefreshedAt),
            CachedTaskCount = cachedTasks.Count
        };
    }

    public IReadOnlyList<MicrosoftTodoListCacheDto> GetCachedLists()
    {
        var scope = ResolveCacheScope();
        return scope.IsResolved
            ? cacheRepository.GetLists(scope.AccountName, scope.UserProfileId)
            : [];
    }

    public IReadOnlyList<MicrosoftTodoTaskCacheDto> GetCachedTasks()
    {
        var scope = ResolveCacheScope();
        return scope.IsResolved
            ? cacheRepository.GetTasks(scope.AccountName, scope.UserProfileId)
            : [];
    }

    public async Task<RowOpResult<MicrosoftTodoTaskCacheDto>> SetTodoCompletedAsync(MicrosoftTodoTaskCacheDto todoTask, bool isCompleted, MicrosoftTodoImportContext? context = null)
    {
        context ??= CaptureImportContext();
        CommitImportState(context, () => { });
        if (string.IsNullOrWhiteSpace(todoTask.ExternalListId) || string.IsNullOrWhiteSpace(todoTask.ExternalTaskId))
        {
            return new RowOpResult<MicrosoftTodoTaskCacheDto>(todoTask) { Success = false, ErrorMessage = "Microsoft To Do task identity is missing." };
        }

        try
        {
            if (context.IsCloudMode)
            {
                var cloudUpdated = await RunOwnedCloudOperationAsync(context, token => apiClient.SetMicrosoftTodoCompletionAsync(todoTask.ExternalListId, todoTask.ExternalTaskId, isCompleted, accountAccessToken: token));
                var userProfileId = context.Account?.AccountId;
                if (userProfileId == null)
                {
                    return new RowOpResult<MicrosoftTodoTaskCacheDto>(todoTask)
                    {
                        Success = false,
                        ErrorMessage = "Sign in to Kanban Tasker before updating Microsoft To Do tasks."
                    };
                }

                var status = await RunOwnedCloudOperationAsync(context, token => apiClient.GetMicrosoftTodoStatusAsync(accountAccessToken: token));
                var accountName = !string.IsNullOrWhiteSpace(status.AccountName) ? status.AccountName : cloudUpdated.AccountName;
                MicrosoftTodoTaskCacheDto cloudCached = cloudUpdated;
                CommitImportState(context, () => cloudCached = cacheRepository.UpsertTask(accountName, cloudUpdated, userProfileId));
                return new RowOpResult<MicrosoftTodoTaskCacheDto>(cloudCached) { Success = true };
            }

            var account = await graphService.GetSignedInAccountAsync();
            CommitImportState(context, () => { });
            if (string.IsNullOrWhiteSpace(account))
            {
                return new RowOpResult<MicrosoftTodoTaskCacheDto>(todoTask) { Success = false, ErrorMessage = "Sign in to Microsoft To Do before changing task status." };
            }

            var updated = await graphService.SetTaskCompletedAsync(todoTask, isCompleted);
            MicrosoftTodoTaskCacheDto cached = updated;
            CommitImportState(context, () => cached = cacheRepository.UpsertTask(account, updated));
            return new RowOpResult<MicrosoftTodoTaskCacheDto>(cached) { Success = true };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new RowOpResult<MicrosoftTodoTaskCacheDto>(todoTask) { Success = false, ErrorMessage = ex.Message };
        }
    }

    public MicrosoftTodoImportContext CaptureImportContext()
    {
        var generation = backendSessionService.AuthenticationGeneration;
        var context = new MicrosoftTodoImportContext(dataModeService.IsCloudMode,
            new(backendSessionService.GetRememberedUser()?.Id, generation));
        CommitImportState(context, () => { });
        return context;
    }

    public void CommitImportState(MicrosoftTodoImportContext context, Action action)
    {
        void Commit()
        {
            if (context.IsCloudMode != dataModeService.IsCloudMode)
                throw new OperationCanceledException("The workspace mode changed while loading import destinations.");
            action();
        }
        if (!context.IsCloudMode) { Commit(); return; }
        if (context.Account?.AccountId is not int id)
            throw new OperationCanceledException("Sign in before loading cloud import destinations.");
        backendSessionService.CommitAccountState(id, context.Account.AuthenticationGeneration, Commit);
    }

    private async Task<T> RunOwnedCloudOperationAsync<T>(MicrosoftTodoImportContext context, Func<string, Task<T>> read,
        Action? verifyDestination = null)
    {
        CommitImportState(context, () => { });
        var token = await tokenProvider.GetAccessTokenAsync();
        CommitImportState(context, () => { });
        if (string.IsNullOrWhiteSpace(token)) throw new UnauthorizedAccessException("Sign in before loading cloud import destinations.");
        verifyDestination?.Invoke();
        var result = await read(token);
        CommitImportState(context, () => { });
        return result;
    }

    public async Task<IReadOnlyList<WorkspaceDto>> GetImportWorkspacesAsync(MicrosoftTodoImportContext? context = null)
    {
        context ??= CaptureImportContext();
        CommitImportState(context, () => { });
        if (context.IsCloudMode)
            return await RejectCloudDestinationSnapshotAsync<WorkspaceDto>(context);
        var workspaces = workspaceServices.GetWorkspaces();
        CommitImportState(context, () => { });
        return workspaces
            .Where(workspace => workspace.ArchivedAt == null)
            .OrderBy(workspace => workspace.Name)
            .ToList();
    }

    public async Task<IReadOnlyList<BoardDto>> GetImportBoardsAsync(int workspaceId, MicrosoftTodoImportContext? context = null)
    {
        context ??= CaptureImportContext();
        CommitImportState(context, () => { });
        if (workspaceId <= 0)
        {
            return [];
        }

        if (context.IsCloudMode)
        {
            return await RejectCloudDestinationSnapshotAsync<BoardDto>(context);
        }

        using var db = dbContextFactory.CreateDbContext();
        return await db.Boards
            .AsNoTracking()
            .Where(board => board.WorkspaceId == workspaceId && board.ArchivedAt == null)
            .OrderBy(board => board.Name)
            .Select(board => board.ToDto(includeTasks: false))
            .ToListAsync();
    }

    public async Task<IReadOnlyList<string>> GetImportColumnsAsync(int workspaceId, int boardId, MicrosoftTodoImportContext? context = null)
    {
        context ??= CaptureImportContext();
        CommitImportState(context, () => { });
        if (workspaceId <= 0 || boardId <= 0)
        {
            return [];
        }

        if (context.IsCloudMode)
        {
            return await RejectCloudDestinationSnapshotAsync<string>(context);
        }

        using var db = dbContextFactory.CreateDbContext();
        var boardExists = await db.Boards.AnyAsync(board => board.Id == boardId && board.WorkspaceId == workspaceId && board.ArchivedAt == null);
        if (!boardExists)
        {
            return [];
        }

        var columns = await db.Columns
            .Where(column => column.BoardId == boardId)
            .OrderBy(column => column.Position)
            .ToListAsync();
        if (columns.Count == 0)
        {
            columns = KanbanDatabaseInitializer.CreateDefaultColumns(boardId)
                .Select(column => column.ToEntity())
                .ToList();
            db.Columns.AddRange(columns);
            await db.SaveChangesAsync();
        }

        return columns
            .OrderBy(column => column.Position)
            .Select(column => column.ColumnName)
            .ToList();
    }

    public async Task RefreshAsync()
    {
        if (dataModeService.IsCloudMode)
        {
            var userProfileId = GetRememberedCloudUserProfileId()
                ?? throw new InvalidOperationException("Sign in to Kanban Tasker before refreshing Microsoft To Do.");
            var snapshot = await apiClient.RefreshMicrosoftTodoAsync();
            ReplaceCloudCache(snapshot, userProfileId);
            return;
        }

        var account = await graphService.GetSignedInAccountAsync();
        var lists = await graphService.GetListsAsync();
        account = await graphService.GetSignedInAccountAsync() ?? account;
        if (string.IsNullOrWhiteSpace(account))
        {
            throw new InvalidOperationException("Microsoft sign-in completed, but no account was returned. Try signing out and back in from Settings.");
        }

        settings.Set(LastMicrosoftAccountSettingKey, account);

        cacheRepository.ReplaceLists(account, lists);
        foreach (var list in lists)
        {
            var tasks = await graphService.GetTasksAsync(list);
            cacheRepository.ReplaceTasksForList(account, list.ExternalListId, tasks);
        }
    }

    public Task<MicrosoftTodoBulkResultDto> AddToKanbanAsync(IReadOnlyList<MicrosoftTodoTaskCacheDto> todoTasks, MicrosoftTodoAddOptions options, MicrosoftTodoImportContext? context = null) =>
        AddToKanbanCoreAsync(todoTasks, options, context, null);

    public Task<MicrosoftTodoBulkResultDto> AddToOwnedDestinationAsync(IReadOnlyList<MicrosoftTodoTaskCacheDto> tasks,
        MicrosoftTodoAddOptions options, MicrosoftTodoImportContext owner, Action verifyDestination) =>
        AddToKanbanCoreAsync(tasks, options, owner, verifyDestination);

    private async Task<MicrosoftTodoBulkResultDto> AddToKanbanCoreAsync(IReadOnlyList<MicrosoftTodoTaskCacheDto> todoTasks,
        MicrosoftTodoAddOptions options, MicrosoftTodoImportContext? context, Action? verifyDestination)
    {
        context ??= CaptureImportContext();
        CommitImportState(context, () => { });
        if (context.IsCloudMode)
        {
            var request = new MicrosoftTodoBulkImportRequestDto
            {
                Options = options,
                Tasks = todoTasks
                    .Where(task => !string.IsNullOrWhiteSpace(task.ExternalListId) && !string.IsNullOrWhiteSpace(task.ExternalTaskId))
                    .Select(task => new MicrosoftTodoTaskReferenceDto
                    {
                        ListId = task.ExternalListId,
                        TaskId = task.ExternalTaskId
                    })
                    .ToList()
            };
            return await RunOwnedCloudOperationAsync(context, token => apiClient.ImportMicrosoftTodoTasksAsync(request, accountAccessToken: token), verifyDestination);
        }

        var result = new MicrosoftTodoBulkResultDto();
        foreach (var task in todoTasks)
        {
            var op = await CopyToKanbanAsync(task, options, context);
            if (op.Success)
            {
                result.Succeeded++;
            }
            else
            {
                result.Failed++;
                result.Messages.Add($"{task.Title}: {op.ErrorMessage}");
            }
        }

        return result;
    }

    public Task<RowOpResult<TaskDto>> CopyToKanbanAsync(MicrosoftTodoTaskCacheDto todoTask, MicrosoftTodoAddOptions options, MicrosoftTodoImportContext? context = null) =>
        CopyToKanbanCoreAsync(todoTask, options, context, null);

    public Task<RowOpResult<TaskDto>> CopyToOwnedDestinationAsync(MicrosoftTodoTaskCacheDto task,
        MicrosoftTodoAddOptions options, MicrosoftTodoImportContext owner, Action verifyDestination) =>
        CopyToKanbanCoreAsync(task, options, owner, verifyDestination);

    private async Task<RowOpResult<TaskDto>> CopyToKanbanCoreAsync(MicrosoftTodoTaskCacheDto todoTask,
        MicrosoftTodoAddOptions options, MicrosoftTodoImportContext? context, Action? verifyDestination)
    {
        context ??= CaptureImportContext();
        CommitImportState(context, () => { });
        var workspaceId = await ResolveWorkspaceIdAsync(options.WorkspaceId, context);
        CommitImportState(context, () => { });
        if (workspaceId <= 0)
        {
            return new RowOpResult<TaskDto>(new TaskDto()) { Success = false, ErrorMessage = "Choose a workspace before importing." };
        }

        var result = context.IsCloudMode
            ? await CopyToCloudKanbanAsync(workspaceId, todoTask, options, context, verifyDestination)
            : await CopyToLocalKanbanAsync(workspaceId, todoTask, options);
        CommitImportState(context, () => { });
        return result;
    }

    private async Task<RowOpResult<TaskDto>> CopyToCloudKanbanAsync(int workspaceId, MicrosoftTodoTaskCacheDto todoTask, MicrosoftTodoAddOptions options, MicrosoftTodoImportContext context,
        Action? verifyDestination)
    {
        if (string.IsNullOrWhiteSpace(todoTask.ExternalListId) || string.IsNullOrWhiteSpace(todoTask.ExternalTaskId))
        {
            return new RowOpResult<TaskDto>(new TaskDto()) { Success = false, ErrorMessage = "Microsoft To Do task identity is missing." };
        }

        options.WorkspaceId = workspaceId;
        var imported = await RunOwnedCloudOperationAsync(context, token =>
            apiClient.ImportMicrosoftTodoTaskAsync(todoTask.ExternalListId, todoTask.ExternalTaskId, options, accountAccessToken: token), verifyDestination);
        return new RowOpResult<TaskDto>(imported) { Success = true };
    }

    private async Task<RowOpResult<TaskDto>> CopyToLocalKanbanAsync(int workspaceId, MicrosoftTodoTaskCacheDto todoTask, MicrosoftTodoAddOptions options)
    {
        using var db = dbContextFactory.CreateDbContext();
        var boardExists = await db.Boards.AnyAsync(board => board.Id == options.BoardId && board.WorkspaceId == workspaceId && board.ArchivedAt == null);
        if (!boardExists)
        {
            return new RowOpResult<TaskDto>(new TaskDto()) { Success = false, ErrorMessage = "Choose a board in the selected workspace before importing." };
        }

        var task = BuildTask(todoTask, options);
        task.Category = string.IsNullOrWhiteSpace(task.Category) ? "Open" : task.Category.Trim();
        task.CreatedAt ??= DateTimeOffset.Now;
        task.UpdatedAt = task.CreatedAt;
        task.PositionKey = GetNextLocalPositionKey(db, task.BoardId, task.Category);

        var entity = task.ToEntity();
        db.Tasks.Add(entity);
        await db.SaveChangesAsync();

        tagRepository.UpsertNames(SplitTags(task.Tags), workspaceId);
        await ImportChecklistItemsToLocalAsync(entity.Id, todoTask.ExternalListId, todoTask.ExternalTaskId);

        using var readDb = dbContextFactory.CreateDbContext();
        var saved = (await readDb.Tasks
            .AsNoTracking()
            .Include(item => item.Board)
            .Include(item => item.Steps)
            .SingleOrDefaultAsync(item => item.Id == entity.Id))
            ?.ToDto() ?? task;
        saved.Id = entity.Id;
        return new RowOpResult<TaskDto>(saved) { Success = true };
    }

    private async Task ImportChecklistItemsToCloudAsync(int workspaceId, int taskId, string listId, string externalTaskId)
    {
        var items = await graphService.GetChecklistItemsAsync(listId, externalTaskId);
        foreach (var item in items.Select((value, index) => (value, index)))
        {
            await apiClient.SaveStepAsync(workspaceId, new TaskStepDto
            {
                TaskId = taskId,
                Title = item.value.Title,
                IsComplete = item.value.IsChecked,
                Position = item.index
            });
        }
    }

    private async Task ImportChecklistItemsToLocalAsync(int taskId, string listId, string externalTaskId)
    {
        var items = await graphService.GetChecklistItemsAsync(listId, externalTaskId);
        using var db = dbContextFactory.CreateDbContext();
        db.Steps.AddRange(items.Select((item, index) => new TaskStepEntity
        {
            TaskId = taskId,
            Title = item.Title,
            IsComplete = item.IsChecked,
            CompletedAt = item.IsChecked ? DateTimeOffset.Now : null,
            Position = index
        }));
        await db.SaveChangesAsync();
    }

    private async Task<int> ResolveWorkspaceIdAsync(int requestedWorkspaceId, MicrosoftTodoImportContext context)
    {
        if (requestedWorkspaceId > 0)
        {
            return requestedWorkspaceId;
        }

        if (workspaceSelectionService.CurrentWorkspaceId is > 0)
        {
            return workspaceSelectionService.CurrentWorkspaceId.Value;
        }

        if (await SupportsDestinationPagingAsync(context))
            return (await ReadWorkspacesAsync(string.Empty, new() { PageSize = 1 }, context, default)).Items.FirstOrDefault()?.Id ?? 0;
        return (await GetImportWorkspacesAsync(context)).FirstOrDefault()?.Id ?? 0;
    }

    private static long GetNextLocalPositionKey(KanbanDbContext db, int boardId, string category)
    {
        var lastPosition = db.Tasks
            .Where(task => task.BoardId == boardId && task.Category == category && !task.IsArchived)
            .OrderByDescending(task => task.PositionKey)
            .Select(task => (long?)task.PositionKey)
            .FirstOrDefault();
        return (lastPosition ?? 0) + TaskOrdering.PositionKeyStep;
    }

    private static TaskDto BuildTask(MicrosoftTodoTaskCacheDto todoTask, MicrosoftTodoAddOptions options) => new()
    {
        BoardId = options.BoardId,
        Category = string.IsNullOrWhiteSpace(options.ColumnName) ? "Open" : options.ColumnName,
        Title = todoTask.Title,
        Description = todoTask.Body,
        ColorKey = MapPriority(todoTask.Importance, options.Priority, options.MapImportantToHigh),
        Tags = todoTask.Categories,
        CreatedAt = DateTimeOffset.Now,
        StartAt = options.PreserveDates ? todoTask.StartAt : null,
        DueAt = options.PreserveDates ? todoTask.DueAt : null,
        DueDate = options.PreserveDates ? todoTask.DueAt?.ToString("d") ?? string.Empty : string.Empty,
        TimeDue = options.PreserveDates ? todoTask.DueAt?.ToString("HH:mm") ?? string.Empty : string.Empty,
        ReminderTime = options.PreserveDates && todoTask.ReminderAt != null ? "At Time of Due Date" : "None",
        ReminderOffsetMinutes = !options.PreserveDates || todoTask.ReminderAt == null || todoTask.DueAt == null
            ? -1
            : Math.Max(0, (int)Math.Round((todoTask.DueAt.Value - todoTask.ReminderAt.Value).TotalMinutes)),
        FinishedAt = todoTask.Status.Equals("completed", StringComparison.OrdinalIgnoreCase) ? DateTimeOffset.Now : null
    };

    private static string MapPriority(string importance, string fallbackPriority, bool mapImportantToHigh)
    {
        if (mapImportantToHigh && importance.Equals("high", StringComparison.OrdinalIgnoreCase))
        {
            return "High";
        }

        return string.IsNullOrWhiteSpace(fallbackPriority) ? "None" : fallbackPriority;
    }

    private static IEnumerable<string> SplitTags(string tags) =>
        (tags ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase);

    private void ReplaceCloudCache(MicrosoftTodoSnapshotDto snapshot, int userProfileId)
    {
        var account = !string.IsNullOrWhiteSpace(snapshot.AccountName)
            ? snapshot.AccountName
            : snapshot.Summary.AccountName;
        if (string.IsNullOrWhiteSpace(account))
        {
            account = snapshot.Tasks.FirstOrDefault()?.AccountName
                ?? snapshot.Lists.FirstOrDefault()?.AccountName
                ?? "Microsoft To Do";
        }

        cacheRepository.ReplaceLists(account, snapshot.Lists, userProfileId);
        cacheRepository.ReplaceTasks(account, snapshot.Tasks, userProfileId);
    }

    private CacheScope ResolveCacheScope()
    {
        if (dataModeService.IsCloudMode)
        {
            var userProfileId = GetRememberedCloudUserProfileId();
            return userProfileId is > 0
                ? new CacheScope(null, userProfileId, true)
                : CacheScope.Unresolved;
        }

        var account = GetRememberedLocalAccount();
        return !string.IsNullOrWhiteSpace(account)
            ? new CacheScope(account, null, true)
            : CacheScope.Unresolved;
    }

    private int? GetRememberedCloudUserProfileId()
    {
        var userProfileId = backendSessionService.GetRememberedUser()?.Id;
        return userProfileId is > 0 ? userProfileId : null;
    }

    private string? GetRememberedLocalAccount()
    {
        var account = settings.Get(LastMicrosoftAccountSettingKey, string.Empty);
        return string.IsNullOrWhiteSpace(account) ? null : account;
    }

    private readonly record struct CacheScope(string? AccountName, int? UserProfileId, bool IsResolved)
    {
        public static CacheScope Unresolved { get; } = new(null, null, false);
    }
}
