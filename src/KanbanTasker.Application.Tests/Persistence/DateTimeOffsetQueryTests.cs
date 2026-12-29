using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Lists;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Ef;
using KanbanTasker.DataAccess.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace KanbanTasker.Application.Tests.Persistence;

public sealed class DateTimeOffsetQueryTests
{
    [Fact]
    public async Task CapturedLocalListScopeCannotFollowAmbientWorkspaceChange()
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        int originalId;
        int replacementId;
        await using (var db = fixture.CreateContext())
        {
            var original = new WorkspaceEntity { Name = "Original", Slug = "original" };
            var replacement = new WorkspaceEntity { Name = "Replacement", Slug = "replacement" };
            db.AddRange(original, replacement);
            await db.SaveChangesAsync();
            originalId = original.Id;
            replacementId = replacement.Id;
        }
        var context = new MutableWorkspaceContext { CurrentWorkspaceId = originalId };
        var service = new EfListServices(fixture, context);
        var captured = service.ForWorkspace(originalId);
        context.CurrentWorkspaceId = replacementId;
        var result = captured.SaveList(new() { Name = "Captured write" });
        Assert.True(result.Success);
        Assert.Equal(originalId, result.Entity.WorkspaceId);
        await using var verification = fixture.CreateContext();
        Assert.Equal(originalId, (await verification.Lists.SingleAsync()).WorkspaceId);
        Assert.Empty(service.GetLists());
    }

    private sealed class MutableWorkspaceContext : IWorkspaceContext
    {
        public int? CurrentWorkspaceId { get; set; }
    }

    [Fact]
    public async Task LocalDeletionJobs_Sqlite_IncludesDueInstantsAndExcludesFutureJobs()
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        var now = new DateTimeOffset(2026, 3, 8, 7, 30, 0, TimeSpan.Zero);
        await using (var db = fixture.CreateContext())
        {
            db.LocalFileDeletionJobs.AddRange(
                CreateDeletionJob("overdue", now.AddMinutes(-1)),
                CreateDeletionJob("same instant with offset", now.ToOffset(TimeSpan.FromHours(-4))),
                CreateDeletionJob("exactly due", now),
                CreateDeletionJob("future", now.AddMilliseconds(1)),
                CreateDeletionJob("not queued", now.AddMinutes(-2), "failed"));
            await db.SaveChangesAsync();
        }

        await using var queryContext = fixture.CreateContext();
        var jobs = await LocalFileDeletionJobQueries.GetDueAsync(queryContext, now, 50);

        Assert.Equal(
            ["overdue", "same instant with offset", "exactly due"],
            jobs.Select(job => job.Reason).ToArray());
    }

    [Fact]
    public async Task LocalDeletionJobs_Sqlite_OrdersEqualInstantsByIdAndLimitsTheBatch()
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        var now = new DateTimeOffset(2026, 11, 1, 6, 30, 0, TimeSpan.Zero);
        await using (var db = fixture.CreateContext())
        {
            db.LocalFileDeletionJobs.Add(CreateDeletionJob("future", now.AddMilliseconds(1)));
            for (var index = 0; index < 52; index++)
            {
                var instant = index % 2 == 0
                    ? now
                    : now.ToOffset(TimeSpan.FromHours(-5));
                db.LocalFileDeletionJobs.Add(CreateDeletionJob($"due-{index}", instant));
            }

            await db.SaveChangesAsync();
        }

        await using var queryContext = fixture.CreateContext();
        var jobs = await LocalFileDeletionJobQueries.GetDueAsync(queryContext, now, 50);

        Assert.Equal(50, jobs.Count);
        Assert.Equal(jobs.OrderBy(job => job.Id).Select(job => job.Id), jobs.Select(job => job.Id));
        Assert.DoesNotContain(jobs, job => job.Reason == "future");
    }

    [Fact]
    public void LocalDeletionJobs_Postgres_UsesTypedTimestampComparisonAndOrdering()
    {
        var options = new DbContextOptionsBuilder<KanbanDbContext>()
            .UseNpgsql("Host=localhost;Database=date_query_translation;Username=test;Password=test")
            .Options;
        using var db = new KanbanDbContext(options);

        var sql = LocalFileDeletionJobQueries
            .BuildDueQuery(db, DateTimeOffset.UtcNow, 50)
            .ToQueryString();

        Assert.Contains("\"NextAttemptAt\" <=", sql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"NextAttemptAt\"", sql, StringComparison.Ordinal);
        Assert.Contains("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LocalDeletionJobs_SqlServer_UsesTypedTimestampComparisonAndOrdering()
    {
        var options = new DbContextOptionsBuilder<KanbanDbContext>()
            .UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=DateQueryTranslation")
            .Options;
        using var db = new KanbanDbContext(options);

        var sql = LocalFileDeletionJobQueries
            .BuildDueQuery(db, DateTimeOffset.UtcNow, 50)
            .ToQueryString();

        Assert.Contains("[NextAttemptAt] <=", sql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[NextAttemptAt]", sql, StringComparison.Ordinal);
        Assert.Contains("TOP", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TaskAndListSearches_Sqlite_UseInclusiveInstantRangesAndKeepNullDueDates()
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        var lower = new DateTimeOffset(2026, 3, 8, 6, 30, 0, TimeSpan.Zero);
        var upper = new DateTimeOffset(2026, 3, 8, 7, 30, 0, TimeSpan.Zero);
        var workspaceId = 0;
        var listId = 0;
        await using (var db = fixture.CreateContext())
        {
            var workspace = new WorkspaceEntity { Name = "Date tests", Slug = "date-tests" };
            db.Workspaces.Add(workspace);
            await db.SaveChangesAsync();

            var board = new BoardEntity { WorkspaceId = workspace.Id, Name = "Board" };
            var list = new TaskListEntity
            {
                WorkspaceId = workspace.Id,
                Name = "List",
                NormalizedName = "LIST"
            };
            db.Boards.Add(board);
            db.Lists.Add(list);
            await db.SaveChangesAsync();

            workspaceId = workspace.Id;
            listId = list.Id;
            db.Tasks.AddRange(
                CreateTask(board.Id, "no due date", null, 0),
                CreateTask(board.Id, "lower boundary", lower.ToOffset(TimeSpan.FromHours(-5)), 1),
                CreateTask(board.Id, "upper boundary", upper.ToOffset(TimeSpan.FromHours(-4)), 2),
                CreateTask(board.Id, "before range", lower.AddMilliseconds(-1), 3),
                CreateTask(board.Id, "after range", upper.AddMilliseconds(1), 4));
            db.ListItems.AddRange(
                CreateListItem(list.Id, "no due date", null, 0),
                CreateListItem(list.Id, "lower boundary", lower.ToOffset(TimeSpan.FromHours(-5)), 1),
                CreateListItem(list.Id, "upper boundary", upper.ToOffset(TimeSpan.FromHours(-4)), 2),
                CreateListItem(list.Id, "before range", lower.AddMilliseconds(-1), 3),
                CreateListItem(list.Id, "after range", upper.AddMilliseconds(1), 4));
            await db.SaveChangesAsync();
        }

        var options = new TaskSearchOptions { From = lower, To = upper };
        var taskRepository = new EfTaskRepository(fixture, new FixedWorkspaceContext(workspaceId));
        Assert.Equal(
            ["no due date", "lower boundary", "upper boundary"],
            taskRepository.Search(options, includeDetails: false).Select(task => task.Title).ToArray());

        var listOptions = new TaskListItemSearchOptions
        {
            IncludeCompleted = true,
            From = lower,
            To = upper
        };
        var localListService = new EfListServices(fixture, new FixedWorkspaceContext(workspaceId));
        Assert.Equal(
            ["no due date", "lower boundary", "upper boundary"],
            localListService.GetItems(listId, listOptions).Select(item => item.Title).ToArray());

        var workspaceListService = new WorkspaceListService(
            fixture,
            new FixedWorkspaceProvisioningService(workspaceId),
            new AllowAllBillingFeatureGate());
        Assert.Equal(
            ["no due date", "lower boundary", "upper boundary"],
            (await workspaceListService.GetItemsAsync(listId, listOptions)).Select(item => item.Title).ToArray());
    }

    private static LocalFileDeletionJobEntity CreateDeletionJob(
        string reason,
        DateTimeOffset nextAttemptAt,
        string status = "queued") =>
        new()
        {
            StoragePath = $"ignored-{reason}",
            Reason = reason,
            Status = status,
            NextAttemptAt = nextAttemptAt,
            CreatedAt = nextAttemptAt,
            UpdatedAt = nextAttemptAt
        };

    private static TaskEntity CreateTask(
        int boardId,
        string title,
        DateTimeOffset? dueAt,
        long positionKey) =>
        new()
        {
            BoardId = boardId,
            Title = title,
            Category = "Open",
            PositionKey = positionKey,
            DueAt = dueAt
        };

    private static TaskListItemEntity CreateListItem(
        int listId,
        string title,
        DateTimeOffset? dueAt,
        int sortOrder) =>
        new()
        {
            ListId = listId,
            Title = title,
            DueAt = dueAt,
            SortOrder = sortOrder
        };

    private sealed class FixedWorkspaceContext(int workspaceId) : IWorkspaceContext
    {
        public int? CurrentWorkspaceId => workspaceId;
    }

    private sealed class FixedWorkspaceProvisioningService(int workspaceId) : IWorkspaceProvisioningService
    {
        private WorkspaceSession Session => new(1, workspaceId, "Date tests");

        public Task<WorkspaceSession> GetOrCreateDefaultWorkspaceAsync(CancellationToken cancellationToken = default) => Task.FromResult(Session);
        public Task<WorkspaceSession> GetDefaultWorkspaceAsync(CancellationToken cancellationToken = default) => Task.FromResult(Session);
        public Task<int> GetOrProvisionUserProfileIdAsync(CancellationToken cancellationToken = default) => Task.FromResult(1);
        public Task<WorkspaceSession> GetWorkspaceAsync(int id, CancellationToken cancellationToken = default) => Task.FromResult(Session);
        public Task<WorkspaceDto> GetWorkspaceDetailsAsync(int workspaceId, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(bool includeArchived, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceDto> CreateWorkspaceAsync(WorkspaceDto workspace, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceDto> UpdateWorkspaceAsync(int id, UpdateWorkspaceRequestDto workspace, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ArchiveWorkspaceAsync(int id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceDto> RestoreWorkspaceAsync(int id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class AllowAllBillingFeatureGate : IBillingFeatureGate
    {
        public Task EnsureWorkspaceAccessAllowedAsync(string accountId, CancellationToken cancellationToken = default, bool forceRefresh = false) => Task.CompletedTask;
        public Task EnsureAiAssistantAllowedAsync(string accountId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureWorkspaceCreationAllowedAsync(string accountId, int currentWorkspaceCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<WorkspaceCreationPolicy> GetWorkspaceCreationPolicyAsync(string accountId, CancellationToken cancellationToken = default) =>
            Task.FromResult(WorkspaceCreationPolicy.Unlimited);
        public Task EnsureBoardCreationAllowedAsync(string accountId, int currentBoardCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureTaskCreationAllowedAsync(string accountId, int currentTaskCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureListCreationAllowedAsync(string accountId, int currentListCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureListItemCreationAllowedAsync(string accountId, int currentListItemCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureMicrosoftTodoAllowedAsync(string accountId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureWorkspaceImportAllowedAsync(
            string accountId,
            int currentWorkspaceCount,
            int currentBoardCount,
            int currentTaskCount,
            int currentListCount,
            int currentListItemCount,
            int incomingWorkspaceCount,
            int incomingBoardCount,
            int incomingTaskCount,
            int incomingListCount,
            int incomingListItemCount,
            int incomingAttachmentCount,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<AttachmentStoragePolicy> GetAttachmentStoragePolicyAsync(string accountId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AttachmentStoragePolicy(true, null, false));
    }

    private sealed class SqliteFixture : IDbContextFactory<KanbanDbContext>, IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly DbContextOptions<KanbanDbContext> _options;

        private SqliteFixture(SqliteConnection connection, DbContextOptions<KanbanDbContext> options)
        {
            _connection = connection;
            _options = options;
        }

        public static async Task<SqliteFixture> CreateAsync()
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<KanbanDbContext>()
                .UseSqlite(connection)
                .Options;
            var fixture = new SqliteFixture(connection, options);
            await using var db = fixture.CreateContext();
            await db.Database.EnsureCreatedAsync();
            return fixture;
        }

        public KanbanDbContext CreateContext() => new(_options);
        public KanbanDbContext CreateDbContext() => CreateContext();
        public Task<KanbanDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateContext());
        public ValueTask DisposeAsync() => _connection.DisposeAsync();
    }
}
