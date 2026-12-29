using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Ef;
using KanbanTasker.DataAccess.Services;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.Agenda;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class LocalAgendaChecklistTests
{
    [Fact]
    public async Task SqlitePreviewAndPagesAreBoundedOwnedAndSaveDoesNotCompleteOrRescheduleTask()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var database = new Factory(new DbContextOptionsBuilder<KanbanDbContext>().UseSqlite(connection).Options);
        await using var db = database.CreateDbContext();
        await db.Database.EnsureCreatedAsync();
        foreach (var command in CollectionRevisionTriggersV1.Create("Microsoft.EntityFrameworkCore.Sqlite"))
            await db.Database.ExecuteSqlRawAsync(command);
        var workspace = new WorkspaceEntity { Name = "Owned", Slug = "agenda-owned" };
        var task = new TaskEntity { Title = "Keep parent", Category = "Open", DueAt = DateTimeOffset.Parse("2026-10-30T12:00:00Z"),
            Board = new BoardEntity { Name = "Board", Workspace = workspace } };
        task.Steps = Enumerable.Range(1, 1000).Select(i => new TaskStepEntity { Title = $"Step {i}", Position = i, IsComplete = i % 2 == 0 }).ToList();
        db.Add(task); await db.SaveChangesAsync();
        var tasks = new EfTaskServices(new EfTaskRepository(database, new Workspace(workspace.Id)), null!, null!,
            new EfStepRepository(database), null!, null!, null!, null!, null!, new Workspace(workspace.Id));
        var sessions = new LocalAgendaChecklistSessionFactory(database, tasks);
        var current = true;
        var session = sessions.Capture("test", workspace.Id, task.Id, () => current);
        var preview = await session.ReadAsync(new(null), 3, default);
        Assert.Equal(3, preview.Items.Count); Assert.Equal(1000, preview.TotalCount); Assert.Equal(500, preview.StepCounts!.CompletedCount);
        var next = await session.ReadAsync(new(preview.NextCursor), 50, default);
        Assert.Equal(50, next.Items.Count); Assert.Equal("Step 4", next.Items[0].Title);
        var previous = await session.ReadAsync(new(null, BeforeTaskId: next.Items[0].Id), 50, default);
        Assert.Equal(preview.Items.Select(step => step.Id), previous.Items.Select(step => step.Id));
        var owned = await session.ReadOwnedStepAsync(preview.Items[0].Id);
        // Another window renamed and reordered it after our preview/read.
        await db.Steps.Where(row => row.Id == owned.Id).ExecuteUpdateAsync(setters => setters
            .SetProperty(row => row.Title, "Renamed elsewhere").SetProperty(row => row.Position, -1));
        owned.IsComplete = true;
        await session.SaveAsync(owned);
        var saved = await session.ReadOwnedStepAsync(owned.Id);
        Assert.True(saved.IsComplete); Assert.NotNull(saved.CompletedAt);
        Assert.Equal("Renamed elsewhere", saved.Title); Assert.Equal(-1, saved.Position);
        var after = await session.ReadAsync(new(null), 3, default);
        Assert.Equal(501, after.StepCounts!.CompletedCount); Assert.NotEqual(preview.CollectionVersion, after.CollectionVersion);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ReadAsync(new(preview.NextCursor), 50, default));
        var parent = await db.Tasks.AsNoTracking().SingleAsync();
        Assert.Null(parent.FinishedAt); Assert.Equal("Open", parent.Category); Assert.Equal(task.DueAt, parent.DueAt);
        saved.IsComplete = false; saved.CompletedAt = null;
        await session.SaveAsync(saved);
        Assert.False((await session.ReadOwnedStepAsync(saved.Id)).IsComplete);
        var wrong = sessions.Capture("wrong", workspace.Id + 1, task.Id, () => true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => wrong.ReadOwnedStepAsync(saved.Id));
        current = false;
        await Assert.ThrowsAsync<OperationCanceledException>(() => session.SaveAsync(saved));
    }

    private sealed class Factory(DbContextOptions<KanbanDbContext> options) : IDbContextFactory<KanbanDbContext>
    { public KanbanDbContext CreateDbContext() => new(options); }
    private sealed class Workspace(int id) : IWorkspaceContext { public int? CurrentWorkspaceId => id; }
}
