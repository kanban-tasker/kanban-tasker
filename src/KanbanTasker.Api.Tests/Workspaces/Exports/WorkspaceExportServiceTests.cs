using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Ef;
using KanbanTasker.Shared.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;

namespace KanbanTasker.Api.Tests;

public sealed class WorkspaceExportServiceTests
{
    [Fact]
    public async Task ExportCurrentUserWorkspacesAsync_ExportsOnlyCurrentUsersActiveWorkspaces()
    {
        using var dbFactory = new TestDbFactory();
        await SeedExportGraphAsync(dbFactory);

        var service = new WorkspaceExportService(
            dbFactory,
            new FixedCurrentUserAccessor(new CurrentUser("microsoft", "current-subject", "Current User", "current@example.com", 1)));

        var exports = await service.ExportCurrentUserWorkspacesAsync();

        var export = Assert.Single(exports);
        Assert.Equal("Current Workspace", export.Workspace.Name);
        Assert.DoesNotContain(exports, item => item.Workspace.Name == "Archived Workspace");
        Assert.DoesNotContain(exports, item => item.Workspace.Name == "Other Workspace");

        var board = Assert.Single(export.Boards);
        Assert.Equal("Planning Board", board.Name);
        Assert.Equal(export.Boards.Count, export.Workspace.BoardCount);

        var column = Assert.Single(export.Columns);
        Assert.Equal("Backlog", column.ColumnName);

        var task = Assert.Single(export.Tasks);
        Assert.Equal("Exported task", task.Title);
        Assert.Equal("UX", task.Tags);

        var step = Assert.Single(export.Steps);
        Assert.Equal("Step one", step.Title);
        Assert.True(step.IsComplete);

        var note = Assert.Single(export.NoteVersions);
        Assert.Equal("Note body", note.Content);

        var tag = Assert.Single(export.Tags);
        Assert.Equal("UX", tag.Name);

        var list = Assert.Single(export.Lists);
        Assert.Equal("Checklist", list.Name);
        Assert.Equal(export.Lists.Count, export.Workspace.ListCount);

        var listItem = Assert.Single(export.ListItems);
        Assert.Equal("List item", listItem.Title);
        Assert.Equal("UX", listItem.Tags);

        Assert.Equal(1, export.AttachmentCount);
    }

    [Fact]
    public async Task ExportCurrentUserWorkspacesAsync_ResolvesLegacyProviderSubjectWhenProfileIdIsMissing()
    {
        using var dbFactory = new TestDbFactory();
        await SeedExportGraphAsync(dbFactory);

        var service = new WorkspaceExportService(
            dbFactory,
            new FixedCurrentUserAccessor(new CurrentUser("microsoft", "current-subject", "Current User", "current@example.com")));

        var exports = await service.ExportCurrentUserWorkspacesAsync();

        Assert.Collection(exports, export => Assert.Equal("Current Workspace", export.Workspace.Name));
    }

    [Fact]
    public async Task ExportWorkspaceAsync_KeepsAllChildrenWhenIdsExceedSqliteParameterLimit()
    {
        using var dbFactory = new TestDbFactory();
        await SeedExportGraphAsync(dbFactory);
        await using var db = dbFactory.CreateDbContext();
        var workspace = await db.Workspaces.SingleAsync(row => row.Slug == "current-workspace");
        var board = await db.Boards.SingleAsync();
        for (var i = 0; i < 40; i++)
        {
            db.Boards.Add(new BoardEntity { WorkspaceId = workspace.Id, Name = $"Board {i}" });
            db.Tasks.Add(new TaskEntity { BoardId = board.Id, Title = $"Task {i}", PositionKey = i + 1 });
            db.Lists.Add(new TaskListEntity
            {
                WorkspaceId = workspace.Id, Name = $"List {i}", NormalizedName = $"LIST {i}", SortOrder = i + 2
            });
        }
        await db.SaveChangesAsync();

        // Exercise the real bind limit without materializing tens of thousands of rows in CI.
        await db.Database.OpenConnectionAsync();
        var handle = ((SqliteConnection)db.Database.GetDbConnection()).Handle!;
        var previous = SQLitePCL.raw.sqlite3_limit(handle, SQLitePCL.raw.SQLITE_LIMIT_VARIABLE_NUMBER, 32);
        try
        {
            var export = await WorkspaceExportService.ExportWorkspaceAsync(db, workspace, CancellationToken.None);
            Assert.Equal(41, export.Boards.Count);
            Assert.Equal(41, export.Tasks.Count);
            Assert.Equal(41, export.Lists.Count);
            Assert.Equal("Backlog", Assert.Single(export.Columns).ColumnName);
            Assert.Equal("List item", Assert.Single(export.ListItems).Title);
            Assert.Equal("file.txt", Assert.Single(export.Attachments).FileName);
            Assert.Equal("Step one", Assert.Single(export.Steps).Title);
        }
        finally
        {
            SQLitePCL.raw.sqlite3_limit(handle, SQLitePCL.raw.SQLITE_LIMIT_VARIABLE_NUMBER, previous);
        }
    }

    private static async Task SeedExportGraphAsync(TestDbFactory dbFactory)
    {
        await using var db = dbFactory.CreateDbContext();

        var currentUser = new UserProfileEntity
        {
            Provider = "microsoft",
            SubjectId = "current-subject",
            DisplayName = "Current User",
            Email = "current@example.com"
        };
        var otherUser = new UserProfileEntity
        {
            Provider = "microsoft",
            SubjectId = "other-subject",
            DisplayName = "Other User",
            Email = "other@example.com"
        };
        db.UserProfiles.AddRange(currentUser, otherUser);
        await db.SaveChangesAsync();

        var currentWorkspace = new WorkspaceEntity
        {
            Name = "Current Workspace",
            Description = "Export me",
            Slug = "current-workspace"
        };
        var archivedWorkspace = new WorkspaceEntity
        {
            Name = "Archived Workspace",
            Description = "Skip me",
            Slug = "archived-workspace",
            ArchivedAt = DateTimeOffset.UtcNow
        };
        var otherWorkspace = new WorkspaceEntity
        {
            Name = "Other Workspace",
            Description = "Skip other user",
            Slug = "other-workspace"
        };
        db.Workspaces.AddRange(currentWorkspace, archivedWorkspace, otherWorkspace);
        await db.SaveChangesAsync();

        db.WorkspaceMembers.AddRange(
            new WorkspaceMemberEntity { WorkspaceId = currentWorkspace.Id, UserProfileId = currentUser.Id },
            new WorkspaceMemberEntity { WorkspaceId = archivedWorkspace.Id, UserProfileId = currentUser.Id },
            new WorkspaceMemberEntity { WorkspaceId = otherWorkspace.Id, UserProfileId = otherUser.Id });

        var board = new BoardEntity
        {
            WorkspaceId = currentWorkspace.Id,
            Name = "Planning Board",
            Notes = "Board notes"
        };
        db.Boards.Add(board);
        await db.SaveChangesAsync();

        db.Columns.Add(new ColumnEntity
        {
            BoardId = board.Id,
            ColumnName = "Backlog",
            Position = 1,
            MaxTaskLimit = 10
        });
        db.Tags.Add(new TaskTagEntity
        {
            WorkspaceId = currentWorkspace.Id,
            Name = "UX",
            NormalizedName = "UX",
            ColorHex = "#FDB022"
        });
        var taskList = new TaskListEntity
        {
            WorkspaceId = currentWorkspace.Id,
            Name = "Checklist",
            NormalizedName = "CHECKLIST",
            SortOrder = 1
        };
        db.Lists.Add(taskList);
        await db.SaveChangesAsync();

        var task = new TaskEntity
        {
            BoardId = board.Id,
            Title = "Exported task",
            Description = "Task body",
            Category = "Backlog",
            PositionKey = 100,
            Tags = "UX"
        };
        db.Tasks.Add(task);
        await db.SaveChangesAsync();

        db.Steps.Add(new TaskStepEntity
        {
            TaskId = task.Id,
            Title = "Step one",
            IsComplete = true,
            Position = 1,
            CompletedAt = DateTimeOffset.UtcNow
        });
        db.NoteVersions.Add(new TaskNoteVersionEntity
        {
            TaskId = task.Id,
            Content = "Note body",
            Version = 1
        });
        db.Attachments.Add(new TaskAttachmentEntity
        {
            WorkspaceId = currentWorkspace.Id,
            TaskId = task.Id,
            FileName = "file.txt",
            OriginalFileName = "file.txt",
            ContentType = "text/plain",
            SizeBytes = 12,
            StorageProvider = "local",
            StoragePath = "attachments/file.txt",
            UploadStatus = "active"
        });
        db.ListItems.Add(new TaskListItemEntity
        {
            ListId = taskList.Id,
            Title = "List item",
            Notes = "List notes",
            Tags = "UX",
            SortOrder = 1
        });
        await db.SaveChangesAsync();
    }

    private sealed record Scope(int? CurrentWorkspaceId) : IWorkspaceContext;

    [Fact]
    public async Task TaskGraphs_PreserveAllChildrenAndWorkspaceBoundariesAcrossSplitReads()
    {
        using var factory = new TestDbFactory();
        await SeedExportGraphAsync(factory);
        await using var db = factory.CreateDbContext();
        var row = await db.Tasks.Include(t => t.Board).SingleAsync();
        db.Steps.Add(new TaskStepEntity { TaskId = row.Id, Title = "Second", Position = 2 });
        db.NoteVersions.Add(new TaskNoteVersionEntity { TaskId = row.Id, Content = "Next", Version = 2 });
        await db.SaveChangesAsync();

        var export = Assert.Single(await TaskGraphReads.ExportAsync(db, [row.BoardId], CancellationToken.None));
        Assert.Equal(2, export.Steps.Count);
        Assert.Equal(2, export.NoteVersions.Count);
        Assert.Null(db.Database.CurrentTransaction);
        var tasks = new EfTaskRepository(factory, new Scope(row.Board!.WorkspaceId));
        var detail = Assert.Single(tasks.GetAll(true));
        Assert.Equal(2, detail.Steps.Count);
        Assert.Equal(2, detail.NoteVersions.Count);
        Assert.Single(detail.Attachments);
        Assert.Empty(tasks.Get(row.Id, false)!.Steps);
        Assert.Null(new EfTaskRepository(factory, new Scope(-1)).Get(row.Id, true));

        await using var outer = await db.Database.BeginTransactionAsync();
        Assert.Empty(await TaskGraphReads.ExportAsync(db, [], CancellationToken.None));
        Assert.Same(outer, db.Database.CurrentTransaction);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TaskGraphReads.ExportAsync(db, [row.BoardId], new CancellationToken(true)));
        Assert.Same(outer, db.Database.CurrentTransaction);
    }

    [Fact]
    public async Task ReadOnlyExportKeepsOneSnapshotAndReleasesItOnCancellation()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var connection = new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(directory.FullName, "snapshot.db"),
                Pooling = false,
                DefaultTimeout = 3
            };
            await using var writer = new KanbanDbContext(new DbContextOptionsBuilder<KanbanDbContext>()
                .UseSqlite(connection.ToString()).Options);
            await writer.Database.EnsureCreatedAsync();
            var space = new WorkspaceEntity { Name = "Drafts", Slug = "drafts" };
            writer.Workspaces.Add(space);
            await writer.SaveChangesAsync();
            var board = new BoardEntity { WorkspaceId = space.Id, Name = "Journal" };
            writer.Boards.Add(board);
            await writer.SaveChangesAsync();
            var task = new TaskEntity { BoardId = board.Id, Title = "First", Category = "Open", PositionKey = 1 };
            writer.Tasks.Add(task);
            await writer.SaveChangesAsync();

            connection.Mode = SqliteOpenMode.ReadOnly;
            var hook = new AfterParentRead();
            await using var reader = new KanbanDbContext(new DbContextOptionsBuilder<KanbanDbContext>()
                .UseSqlite(connection.ToString()).AddInterceptors(hook).Options);
            hook.Run = async () =>
            {
                task.Title = "Second";
                writer.Steps.Add(new TaskStepEntity { TaskId = task.Id, Title = "Edit", Position = 1 });
                await writer.SaveChangesAsync();
            };
            var first = Assert.Single(await TaskGraphReads.ExportAsync(reader, [board.Id], CancellationToken.None));
            Assert.Equal("First", first.Title);
            Assert.Empty(first.Steps);
            Assert.Equal(System.Data.ConnectionState.Closed, reader.Database.GetDbConnection().State);

            await reader.Database.OpenConnectionAsync();
            using var stop = new CancellationTokenSource();
            hook.Run = stop.CancelAsync;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                TaskGraphReads.ExportAsync(reader, [board.Id], stop.Token));
            Assert.Null(reader.Database.CurrentTransaction);
            Assert.Equal(System.Data.ConnectionState.Open, reader.Database.GetDbConnection().State);
            var next = Assert.Single(await TaskGraphReads.ExportAsync(reader, [board.Id], CancellationToken.None));
            Assert.Equal("Second", next.Title);
            Assert.Equal("Edit", Assert.Single(next.Steps).Title);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CallerOwnedWeakTransactionKeepsTaskChildrenInOneStatement()
    {
        using var factory = new TestDbFactory();
        await SeedExportGraphAsync(factory);
        await using var writer = factory.CreateDbContext();
        var row = await writer.Tasks.SingleAsync();
        var hook = new AfterParentRead();
        await using var reader = new KanbanDbContext(new DbContextOptionsBuilder<KanbanDbContext>()
            .UseSqlite(writer.Database.GetConnectionString()).AddInterceptors(hook).Options);
        await reader.Database.OpenConnectionAsync();
        var connection = (SqliteConnection)reader.Database.GetDbConnection();
        await using var transaction = connection.BeginTransaction(System.Data.IsolationLevel.ReadUncommitted, deferred: true);
        await using var outer = await reader.Database.UseTransactionAsync(transaction);

        var export = Assert.Single(await TaskGraphReads.ExportAsync(reader, [row.BoardId], CancellationToken.None));
        Assert.Equal(1, hook.ReaderCount);
        Assert.Equal("Exported task", export.Title);
        Assert.Single(export.Steps);
        Assert.Same(outer, reader.Database.CurrentTransaction);
    }

    private sealed class AfterParentRead : DbCommandInterceptor
    {
        public int ReaderCount { get; private set; }
        private int _reads;
        public Func<Task>? Run { private get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            ReaderCount++;
            if (Run is { } run && ++_reads == 2)
            {
                _reads = 0;
                Run = null;
                await run();
                cancellationToken.ThrowIfCancellationRequested();
            }
            return result;
        }
    }

    private sealed class FixedCurrentUserAccessor(CurrentUser currentUser) : ICurrentUserAccessor
    {
        public CurrentUser GetCurrentUser() => currentUser;
    }
}
