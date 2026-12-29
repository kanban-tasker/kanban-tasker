using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Ef;
using KanbanTasker.Shared.Dto;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace KanbanTasker.Application.Tests.Kanban;

public sealed class TaskActivityRepositoryTests
{
    [Fact]
    public async Task GetByTask_SqliteOrdersActivityInMemory()
    {
        await using var fixture = await ActivityRepositoryFixture.CreateAsync();
        var subject = new EfTaskActivityRepository(fixture.Factory);
        var older = new DateTimeOffset(2026, 7, 5, 10, 0, 0, TimeSpan.Zero);
        var newer = older.AddHours(1);

        subject.Add(new TaskActivityEntryDto
        {
            TaskId = fixture.TaskId,
            Body = "Older update",
            AuthorDisplayName = "You",
            CreatedAt = older
        });
        subject.Add(new TaskActivityEntryDto
        {
            TaskId = fixture.TaskId,
            Body = "Newer update",
            AuthorDisplayName = "You",
            CreatedAt = newer
        });
        var deleted = subject.Add(new TaskActivityEntryDto
        {
            TaskId = fixture.TaskId,
            Body = "Deleted update",
            AuthorDisplayName = "You",
            CreatedAt = newer.AddHours(1)
        });
        subject.Delete(deleted.Id);

        var entries = subject.GetByTask(fixture.TaskId);

        Assert.Equal(["Newer update", "Older update"], entries.Select(entry => entry.Body));
    }

    private sealed class ActivityRepositoryFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private ActivityRepositoryFixture(SqliteConnection connection, TestDbContextFactory factory, int taskId)
        {
            _connection = connection;
            Factory = factory;
            TaskId = taskId;
        }

        public TestDbContextFactory Factory { get; }

        public int TaskId { get; }

        public static async Task<ActivityRepositoryFixture> CreateAsync()
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<KanbanDbContext>()
                .UseSqlite(connection)
                .Options;
            var factory = new TestDbContextFactory(options);
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.EnsureCreatedAsync();

            var workspace = new WorkspaceEntity { Name = "Activity Tests", Slug = "activity-tests" };
            var board = new BoardEntity { Name = "Activity Board", Workspace = workspace };
            var task = new TaskEntity { Board = board, Title = "Activity task", Category = "Open" };
            db.Workspaces.Add(workspace);
            db.Boards.Add(board);
            db.Tasks.Add(task);
            await db.SaveChangesAsync();

            return new ActivityRepositoryFixture(connection, factory, task.Id);
        }

        public ValueTask DisposeAsync() => _connection.DisposeAsync();
    }

    public sealed class TestDbContextFactory(DbContextOptions<KanbanDbContext> options) : IDbContextFactory<KanbanDbContext>
    {
        public KanbanDbContext CreateDbContext() => new(options);

        public ValueTask<KanbanDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromResult(CreateDbContext());
    }
}
