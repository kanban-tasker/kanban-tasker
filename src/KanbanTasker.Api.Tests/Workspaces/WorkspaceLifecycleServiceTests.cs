using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Security;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Tests;

public sealed class WorkspaceLifecycleServiceTests
{
    [Fact]
    public async Task DeletePermanentlyAsync_RemovesWorkspaceGraphAndRetainsSanitizedRecords()
    {
        using var dbFactory = new TestDbFactory();
        var workspaceId = await SeedWorkspaceGraphAsync(dbFactory);
        var service = CreateService(dbFactory);

        var impact = await service.GetDeletionImpactAsync(workspaceId);
        await service.DeletePermanentlyAsync(workspaceId);

        Assert.Equal(1, impact.MemberCount);
        Assert.Equal(1, impact.BoardCount);
        Assert.Equal(1, impact.TaskCount);
        Assert.Equal(1, impact.ListCount);
        Assert.Equal(1, impact.ListItemCount);
        Assert.Equal(1, impact.AttachmentCount);
        Assert.Equal(42, impact.AttachmentBytes);

        await using var db = dbFactory.CreateDbContext();
        Assert.DoesNotContain(db.Workspaces, workspace => workspace.Id == workspaceId);
        Assert.DoesNotContain(db.Boards, board => board.WorkspaceId == workspaceId);
        Assert.DoesNotContain(db.Lists, list => list.WorkspaceId == workspaceId);
        Assert.DoesNotContain(db.Attachments, attachment => attachment.WorkspaceId == workspaceId);

        var feedback = Assert.Single(db.UserFeedback);
        Assert.Null(feedback.WorkspaceId);
        Assert.Equal("Keep this feedback", feedback.Message);

        var tombstone = Assert.Single(db.DeletedWorkspaces);
        Assert.Equal(workspaceId, tombstone.OriginalWorkspaceId);
        Assert.Equal(1, tombstone.MemberCount);
        Assert.Equal(1, tombstone.BoardCount);
        Assert.Equal(1, tombstone.TaskCount);
        Assert.Equal(1, tombstone.ListCount);
        Assert.Equal(1, tombstone.ListItemCount);
        Assert.Equal(1, tombstone.AttachmentCount);
        Assert.Equal(42, tombstone.AttachmentBytes);

        var blobDeletion = Assert.Single(db.AttachmentBlobDeletionJobs);
        Assert.Equal("opaque/workspace/file", blobDeletion.BlobName);
        Assert.Equal("workspace_permanent_deletion", blobDeletion.Reason);
        var localDeletion = Assert.Single(db.LocalFileDeletionJobs);
        Assert.Equal("workspace_permanent_deletion", localDeletion.Reason);
        Assert.Contains(db.AccountSecurityEvents, audit =>
            audit.EventType == AccountSecurityEventNames.WorkspaceDeleted &&
            audit.CorrelationId == tombstone.CorrelationId);

        await service.DeletePermanentlyAsync(workspaceId);
        Assert.Single(db.DeletedWorkspaces);
    }

    [Fact]
    public async Task DeletePermanentlyAsync_RemovesOnlyDependenciesTouchingWorkspaceBeyondSqliteParameterLimit()
    {
        using var dbFactory = new TestDbFactory();
        var workspaceId = await SeedWorkspaceGraphAsync(dbFactory);
        await using var db = dbFactory.CreateDbContext();
        var target = await db.Tasks.SingleAsync();
        var activeId = await db.Workspaces.Where(workspace => workspace.ArchivedAt == null)
            .Select(workspace => workspace.Id).SingleAsync();
        var board = new BoardEntity { WorkspaceId = activeId, Name = "Keep" };
        var first = new TaskEntity { Board = board, Title = "First", PositionKey = 1 };
        var second = new TaskEntity { Board = board, Title = "Second", PositionKey = 2 };
        db.Tasks.AddRange(first, second);
        for (var i = 0; i < 40; i++)
            db.Tasks.Add(new TaskEntity { BoardId = target.BoardId, Title = $"Task {i}", PositionKey = i + 2 });
        db.Dependencies.AddRange(
            new TaskDependencyEntity { BlockingTask = first, BlockedTask = target },
            new TaskDependencyEntity { BlockingTask = target, BlockedTask = second },
            new TaskDependencyEntity { BlockingTask = first, BlockedTask = second });
        await db.SaveChangesAsync();

        // Use the same open connection for the service so the lower bind limit applies to its DELETE.
        await db.Database.OpenConnectionAsync();
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        var previous = SQLitePCL.raw.sqlite3_limit(connection.Handle!, SQLitePCL.raw.SQLITE_LIMIT_VARIABLE_NUMBER, 32);
        try
        {
            await CreateService(new ConnectedFactory(connection)).DeletePermanentlyAsync(workspaceId);
        }
        finally
        {
            SQLitePCL.raw.sqlite3_limit(connection.Handle!, SQLitePCL.raw.SQLITE_LIMIT_VARIABLE_NUMBER, previous);
        }

        await using var verify = dbFactory.CreateDbContext();
        Assert.Equal(41, (await verify.DeletedWorkspaces.SingleAsync()).TaskCount);
        Assert.Equal(activeId, (await verify.Workspaces.SingleAsync()).Id);
        Assert.Equal(new[] { first.Id, second.Id }.Order(), await verify.Tasks.Select(task => task.Id).Order().ToListAsync());
        var retained = await verify.Dependencies.SingleAsync();
        Assert.Equal(first.Id, retained.BlockingTaskId);
        Assert.Equal(second.Id, retained.BlockedTaskId);
    }

    private sealed class ConnectedFactory(SqliteConnection connection) : IDbContextFactory<KanbanDbContext>
    {
        public KanbanDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<KanbanDbContext>().UseSqlite(connection).Options);
    }

    [Fact]
    public async Task DeletePermanentlyAsync_QueuedExportBlocksDeletionWithoutChangingWorkspace()
    {
        using var dbFactory = new TestDbFactory();
        var workspaceId = await SeedWorkspaceGraphAsync(dbFactory);
        await using (var db = dbFactory.CreateDbContext())
        {
            var now = DateTimeOffset.UtcNow;
            db.WorkspaceExportJobs.Add(new WorkspaceExportJobEntity
            {
                Id = Guid.NewGuid(),
                WorkspaceId = workspaceId,
                RequestedByUserProfileId = 1,
                Status = WorkspaceExportStatuses.Queued,
                NextAttemptAt = now,
                CreatedAt = now,
                UpdatedAt = now,
                ExpiresAt = now.AddHours(24)
            });
            await db.SaveChangesAsync();
        }

        var exception = await Assert.ThrowsAsync<WorkspaceException>(() =>
            CreateService(dbFactory).DeletePermanentlyAsync(workspaceId));

        Assert.Equal(WorkspaceException.ExportInProgress, exception.Code);
        await using var verificationDb = dbFactory.CreateDbContext();
        Assert.Contains(verificationDb.Workspaces, workspace => workspace.Id == workspaceId);
        Assert.Empty(verificationDb.DeletedWorkspaces);
        Assert.Empty(verificationDb.AttachmentBlobDeletionJobs);
    }

    [Fact]
    public async Task PurgeExpiredTombstonesAsync_UsesConfiguredBatchLimit()
    {
        using var dbFactory = new TestDbFactory();
        var now = DateTimeOffset.UtcNow;
        await using (var db = dbFactory.CreateDbContext())
        {
            db.DeletedWorkspaces.AddRange(
                CreateTombstone(101, now.AddDays(-3)),
                CreateTombstone(102, now.AddDays(-2)),
                CreateTombstone(103, now.AddDays(-1)),
                CreateTombstone(104, now.AddDays(1)));
            await db.SaveChangesAsync();
        }

        var service = CreateService(dbFactory, cleanupBatchSize: 2);
        Assert.Equal(2, await service.PurgeExpiredTombstonesAsync());

        await using var verificationDb = dbFactory.CreateDbContext();
        Assert.Equal(2, verificationDb.DeletedWorkspaces.Count());
        Assert.Contains(verificationDb.DeletedWorkspaces, item => item.OriginalWorkspaceId == 103);
        Assert.Contains(verificationDb.DeletedWorkspaces, item => item.OriginalWorkspaceId == 104);
    }

    private static WorkspaceLifecycleService CreateService(IDbContextFactory<KanbanDbContext> dbFactory, int cleanupBatchSize = 50)
    {
        var currentUser = new FixedCurrentUserAccessor(new CurrentUser("kanban", "profile:test", "Owner", "owner@example.com", 1));
        return new WorkspaceLifecycleService(
            dbFactory,
            currentUser,
            new WorkspaceOwnerAuthorizationService(currentUser),
            new AttachmentBlobDeletionQueue(
                dbFactory,
                new NullAttachmentStorage(),
                Options.Create(new AttachmentOptions()),
                NullLogger<AttachmentBlobDeletionQueue>.Instance,
                new KanbanTasker.DataAccess.Repositories.Ef.EfAttachmentBlobDeletionRepository(dbFactory)),
            new FixedRequestContextAccessor(),
            new AccountSecurityAuditWriter(dbFactory),
            Options.Create(new WorkspaceLifecycleOptions
            {
                CleanupBatchSize = cleanupBatchSize,
                TombstoneRetentionDays = 365
            }),
            TimeProvider.System);
    }

    private static async Task<int> SeedWorkspaceGraphAsync(TestDbFactory dbFactory)
    {
        await using var db = dbFactory.CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        var user = new UserProfileEntity
        {
            Id = 1,
            Provider = "kanban",
            SubjectId = "profile:test",
            DisplayName = "Owner",
            Email = "owner@example.com"
        };
        var activeWorkspace = new WorkspaceEntity { Id = 10, Name = "Active", Slug = "active" };
        var archivedWorkspace = new WorkspaceEntity
        {
            Id = 11,
            Name = "Archived private content",
            Description = "Must not enter the tombstone",
            Slug = "archived",
            ArchivedAt = now.AddDays(-1)
        };
        db.AddRange(user, activeWorkspace, archivedWorkspace);
        db.WorkspaceMembers.AddRange(
            new WorkspaceMemberEntity { WorkspaceId = activeWorkspace.Id, UserProfileId = user.Id, Role = "Owner" },
            new WorkspaceMemberEntity { WorkspaceId = archivedWorkspace.Id, UserProfileId = user.Id, Role = "Owner" });
        var board = new BoardEntity { WorkspaceId = archivedWorkspace.Id, Name = "Private board" };
        db.Boards.Add(board);
        var list = new TaskListEntity { WorkspaceId = archivedWorkspace.Id, Name = "Private list", NormalizedName = "private list" };
        db.Lists.Add(list);
        await db.SaveChangesAsync();

        var task = new TaskEntity
        {
            BoardId = board.Id,
            Title = "Private task",
            Category = "Backlog",
            PositionKey = 1
        };
        db.Tasks.Add(task);
        db.ListItems.Add(new TaskListItemEntity { ListId = list.Id, Title = "Private list item" });
        await db.SaveChangesAsync();

        db.Attachments.Add(new TaskAttachmentEntity
        {
            WorkspaceId = archivedWorkspace.Id,
            TaskId = task.Id,
            UploadedByUserProfileId = user.Id,
            FileName = "safe.bin",
            OriginalFileName = "private-name.bin",
            ContentType = "application/octet-stream",
            SizeBytes = 42,
            Sha256 = new string('a', 64),
            StorageProvider = "azure-blob",
            BlobContainer = "attachments",
            BlobName = "opaque/workspace/file",
            StoragePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KanbanTasker",
                "Tasks",
                "orphan.bin"),
            UploadStatus = "active",
            ClientUploadId = Guid.NewGuid().ToString("N"),
            CreatedAt = now,
            CompletedAt = now
        });
        db.UserFeedback.Add(new UserFeedbackEntity
        {
            UserProfileId = user.Id,
            WorkspaceId = archivedWorkspace.Id,
            Category = "general",
            Message = "Keep this feedback",
            Status = "new",
            SubmissionState = "completed",
            MetadataJson = "{}",
            CreatedAt = now,
            UpdatedAt = now,
            CompletedAt = now
        });
        await db.SaveChangesAsync();
        return archivedWorkspace.Id;
    }

    private static DeletedWorkspaceEntity CreateTombstone(int originalId, DateTimeOffset expiresAt) => new()
    {
        OriginalWorkspaceId = originalId,
        CorrelationId = $"test:{originalId}",
        DeletedAt = expiresAt.AddDays(-365),
        ExpiresAt = expiresAt
    };

    private sealed class FixedCurrentUserAccessor(CurrentUser currentUser) : ICurrentUserAccessor
    {
        public CurrentUser GetCurrentUser() => currentUser;
    }

    private sealed class FixedRequestContextAccessor : IAccountSecurityRequestContextAccessor
    {
        public AccountSecurityRequestContext Capture(string? clientKind = null, string? deviceName = null) =>
            new(clientKind ?? "test", deviceName ?? "unit-test", "ip-hash", "agent-hash");
    }
}
