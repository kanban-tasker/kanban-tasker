using KanbanTasker.Api.Client;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Ef;
using KanbanTasker.DataAccess.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.DataMode;
using KanbanTasker.WinUI.Services.Notifications;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace KanbanTasker.Application.Tests.Persistence;

public sealed class CapturedLocalTaskScopeTests
{
    [Theory]
    [InlineData("save")]
    [InlineData("archive")]
    [InlineData("delete")]
    public async Task QueuedLocalMutationCannotFollowCloudModeOrWorkspaceChange(string operation)
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var factory = new Factory(new DbContextOptionsBuilder<KanbanDbContext>().UseSqlite(connection).Options);
        int firstWorkspace;
        int secondWorkspace;
        int taskId;
        await using (var db = factory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            var first = new WorkspaceEntity { Name = "First", Slug = "first" };
            var second = new WorkspaceEntity { Name = "Second", Slug = "second" };
            var board = new BoardEntity { Name = "First board", Workspace = first };
            var task = new TaskEntity { Title = "Original", Board = board, Category = "Open" };
            db.AddRange(first, second, board, task);
            await db.SaveChangesAsync();
            firstWorkspace = first.Id;
            secondWorkspace = second.Id;
            taskId = task.Id;
        }

        var workspace = new Workspace { CurrentWorkspaceId = firstWorkspace };
        var mode = new Mode();
        var signal = new Signal();
        var repository = new EfTaskRepository(factory, workspace);
        var columns = new EfColumnRepository(factory);
        var local = new EfTaskServices(repository, columns, new EfAttachmentRepository(factory),
            new EfStepRepository(factory), new EfTaskActivityRepository(factory), new EfNoteRepository(factory),
            new EfDependencyRepository(factory), new EfTagRepository(factory), new EfNotificationRepository(factory), workspace);
        using var handler = new RejectRemote();
        using var http = new HttpClient(handler) { BaseAddress = new("https://never-called.test/") };
        var api = new KanbanApiClient(http);
        var services = new ModeAwareTaskServices(local, new RemoteTaskServices(api, workspace), mode, signal);
        var boards = new ModeAwareBoardServices(new EfBoardServices(new EfBoardRepository(factory, workspace), columns, repository),
            new RemoteBoardServices(api, workspace), mode);
        var capturedTasks = services.CaptureLocalWorkspace(firstWorkspace);
        var capturedBoards = boards.CaptureLocalWorkspace(firstWorkspace);
        var draft = capturedTasks.GetTask(taskId)!;
        draft.Title = "Captured write";
        draft.Tags = "Scoped tag";
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = Task.Run(async () =>
        {
            await release.Task;
            return operation switch
            {
                "save" => capturedTasks.SaveTask(draft).Success,
                "archive" => capturedTasks.ArchiveTask(taskId).Success,
                _ => capturedTasks.DeleteTask(taskId).Success
            };
        });
        workspace.CurrentWorkspaceId = secondWorkspace;
        await mode.SetModeAsync(WorkspaceDataMode.Cloud);
        release.SetResult();
        Assert.True(await queued);
        Assert.Equal(0, handler.Requests);
        Assert.Equal(1, signal.Count);
        Assert.Equal(firstWorkspace, Assert.Single(capturedBoards.GetBoards()).WorkspaceId);
        Assert.Throws<OperationCanceledException>(() => services.CaptureLocalWorkspace(secondWorkspace));
        Assert.Throws<OperationCanceledException>(() => boards.CaptureLocalWorkspace(secondWorkspace));

        await using var verification = factory.CreateDbContext();
        var saved = await verification.Tasks.FindAsync(taskId);
        if (operation == "delete") Assert.Null(saved);
        else if (operation == "archive") Assert.True(saved!.IsArchived);
        else
        {
            Assert.Equal("Captured write", saved!.Title);
            Assert.All(await verification.Tags.ToListAsync(), tag => Assert.Equal(firstWorkspace, tag.WorkspaceId));
        }
    }

    private sealed class Factory(DbContextOptions<KanbanDbContext> options) : IDbContextFactory<KanbanDbContext>
    {
        public KanbanDbContext CreateDbContext() => new(options);
    }

    private sealed class Workspace : IWorkspaceContext
    {
        public int? CurrentWorkspaceId { get; set; }
    }

    private sealed class Mode : IWorkspaceDataModeService
    {
        public event EventHandler? ModeChanged;
        public WorkspaceDataMode CurrentMode { get; private set; }
        public bool IsCloudMode => CurrentMode == WorkspaceDataMode.Cloud;
        public Task SetModeAsync(WorkspaceDataMode mode) { CurrentMode = mode; ModeChanged?.Invoke(this, EventArgs.Empty); return Task.CompletedTask; }
        public string GetSelectedWorkspaceSettingKey() => "test";
    }

    private sealed class Signal : ITaskMutationSignal
    {
        public event EventHandler? Changed;
        public int Count { get; private set; }
        public void Notify() { Count++; Changed?.Invoke(this, EventArgs.Empty); }
    }

    private sealed class RejectRemote : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            throw new InvalidOperationException("A captured local operation reached the remote backend.");
        }
    }
}
