using System.IO.Compression;
using System.Security.Cryptography;
using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Tests;

public sealed class WorkspacePackageExportServiceTests
{
    [Fact]
    public async Task CreateAsync_RejectsDeletingActorBeforeAcceptingExport()
    {
        using var database = new TestDbFactory();
        var (workspaceId, _, _, _) = await SeedWorkspaceAsync(database);
        await using var db = database.CreateDbContext();
        await db.UserProfiles.ExecuteUpdateAsync(setters => setters.SetProperty(profile => profile.DeletionRequestedAt, DateTimeOffset.UtcNow));
        await Assert.ThrowsAsync<KanbanTasker.Application.Account.AccountDeletionPendingException>(() =>
            CreateService(database, new RecordingStorage()).CreateAsync(workspaceId));
        Assert.Empty(await db.WorkspaceExportJobs.ToListAsync());
        Assert.Empty(await db.WorkspaceExportArtifacts.ToListAsync());
    }

    [Fact]
    public async Task Sqlite_ConcurrentCreationKeepsOneActiveExport()
    {
        using var database = new TestDbFactory();
        await VerifyConcurrentCreationAsync(database);
    }

    private static async Task VerifyConcurrentCreationAsync(IDbContextFactory<KanbanDbContext> database)
    {
        var storage = new RecordingStorage();
        var (workspaceId, _, _, _) = await SeedWorkspaceAsync(database);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<Guid> CreateAsync()
        {
            await start.Task;
            return (await CreateService(database, storage).CreateAsync(workspaceId)).Id;
        }

        var requests = Enumerable.Range(0, 4).Select(_ => CreateAsync()).ToArray();
        start.SetResult();
        var identities = await Task.WhenAll(requests);
        Assert.Single(identities.Distinct());
        await using var verify = database.CreateDbContext();
        Assert.Single(await verify.WorkspaceExportJobs.ToListAsync());
    }

    [Fact]
    public async Task LongRunningExportRenewsOwnershipAndDoesNotPreclaimAnotherBatch()
    {
        using var dbFactory = new TestDbFactory();
        var storage = new RecordingStorage();
        var (workspaceId, _, sourceBlob, content) = await SeedWorkspaceAsync(dbFactory);
        storage.Put(sourceBlob, content, "text/plain");
        var service = CreateService(dbFactory, storage);
        var created = await service.CreateAsync(workspaceId);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        storage.OnWrite = async _ =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(50));
        };
        var pending = service.ProcessDueAsync("shared-worker-name");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, await service.ProcessDueAsync("shared-worker-name"));
            await using var initialDb = dbFactory.CreateDbContext();
            var initial = await initialDb.WorkspaceExportJobs.AsNoTracking().SingleAsync(job => job.Id == created.Id);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), deadline.Token);
                await using var verify = dbFactory.CreateDbContext();
                var current = await verify.WorkspaceExportJobs.AsNoTracking().SingleAsync(job => job.Id == created.Id, deadline.Token);
                if (current.LockedUntil > initial.LockedUntil)
                {
                    Assert.Equal(initial.LockedBy, current.LockedBy);
                    break;
                }
            }
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.Equal(1, await pending);
        Assert.Equal(WorkspaceExportStatuses.Completed, (await service.GetAsync(created.Id)).Status);
    }

    [Fact]
    public async Task ProcessDueAsync_BuildsIntegrityCheckedPackageAndDownloadLink()
    {
        using var dbFactory = new TestDbFactory();
        var storage = new RecordingStorage();
        var (workspaceId, attachmentId, sourceBlob, content) = await SeedWorkspaceAsync(dbFactory);
        storage.Put(sourceBlob, content, "text/plain");
        var service = CreateService(dbFactory, storage);

        var created = await service.CreateAsync(workspaceId);
        Assert.Equal(WorkspaceExportStatuses.Queued, created.Status);
        Assert.Equal(1, await service.ProcessDueAsync("worker:test"));

        var completed = await service.GetAsync(created.Id);
        Assert.Equal(WorkspaceExportStatuses.Completed, completed.Status);
        Assert.True(completed.SizeBytes > content.Length);
        var package = Assert.Single(storage.Blobs, item => item.Key.StartsWith("workspace-exports/", StringComparison.Ordinal));
        using var archive = new ZipArchive(new MemoryStream(package.Value), ZipArchiveMode.Read);
        Assert.NotNull(archive.GetEntry("workspace.json"));
        Assert.NotNull(archive.GetEntry("Start here.html"));
        Assert.NotNull(archive.GetEntry("Tasks.csv"));
        Assert.NotNull(archive.GetEntry("Attachments.csv"));
        var attachmentEntry = archive.GetEntry($"attachments/{attachmentId:D10}-attachment.txt");
        Assert.NotNull(attachmentEntry);
        await using var attachmentStream = attachmentEntry.Open();
        using var copied = new MemoryStream();
        await attachmentStream.CopyToAsync(copied);
        Assert.Equal(content, copied.ToArray());

        var link = await service.CreateDownloadLinkAsync(created.Id);
        Assert.Equal($"kanban-workspace-{created.Id:N}.zip", link.FileName);
        Assert.Equal("https", link.Url.Scheme);
    }

    [Fact]
    public async Task ProcessDueAsync_WithoutConfiguredStorageLeavesJobUntouched()
    {
        using var dbFactory = new TestDbFactory();
        var storage = new RecordingStorage(isConfigured: false);
        var service = CreateService(dbFactory, storage);

        Assert.Equal(0, await service.ProcessDueAsync("worker:test"));
    }

    [Fact]
    public async Task CleanupExpiredAsync_OnSqliteHonorsBatchAndQueuesPackages()
    {
        using var dbFactory = new TestDbFactory();
        var storage = new RecordingStorage();
        var now = DateTimeOffset.UtcNow;
        await using (var db = dbFactory.CreateDbContext())
        {
            db.UserProfiles.Add(CreateUser());
            db.WorkspaceExportJobs.AddRange(
                CreateCompletedJob(Guid.NewGuid(), "workspace-exports/1/first.zip", now.AddHours(-2)),
                CreateCompletedJob(Guid.NewGuid(), "workspace-exports/1/second.zip", now.AddHours(-1)),
                CreateCompletedJob(Guid.NewGuid(), "workspace-exports/1/future.zip", now.AddHours(1)));
            await db.SaveChangesAsync();
        }

        var service = CreateService(dbFactory, storage, cleanupBatchSize: 1);
        Assert.Equal(1, await service.CleanupExpiredAsync());

        await using var verificationDb = dbFactory.CreateDbContext();
        Assert.Equal(1, verificationDb.WorkspaceExportJobs.Count(job => job.Status == WorkspaceExportStatuses.Expired));
        Assert.Single(verificationDb.AttachmentBlobDeletionJobs);
    }

    [Fact]
    public async Task ProcessDueAsync_WhenAWorkerLosesItsClaim_DoesNotQueueTheWinningPackageForDeletion()
    {
        using var dbFactory = new TestDbFactory();
        var storage = new RecordingStorage();
        var (workspaceId, _, sourceBlob, content) = await SeedWorkspaceAsync(dbFactory);
        storage.Put(sourceBlob, content, "text/plain");
        var service = CreateService(dbFactory, storage);
        var created = await service.CreateAsync(workspaceId);
        string? losingAttemptBlob = null;
        storage.OnWrite = async blobName =>
        {
            losingAttemptBlob = blobName;
            storage.OnWrite = null;
            await using var claimDb = dbFactory.CreateDbContext();
            await claimDb.WorkspaceExportJobs
                .Where(job => job.Id == created.Id)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(job => job.LockedBy, "worker:replacement"));
        };

        Assert.Equal(1, await service.ProcessDueAsync("worker:stale"));

        await using (var retryDb = dbFactory.CreateDbContext())
        {
            await retryDb.WorkspaceExportJobs
                .Where(job => job.Id == created.Id)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(job => job.Status, WorkspaceExportStatuses.Queued)
                    .SetProperty(job => job.LockedBy, string.Empty)
                    .SetProperty(job => job.LockedUntil, (DateTimeOffset?)null)
                    .SetProperty(job => job.NextAttemptAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }

        Assert.Equal(1, await service.ProcessDueAsync("worker:replacement"));

        var recovery = new WorkspaceExportArtifactRecovery(
            new KanbanTasker.DataAccess.Repositories.Ef.EfWorkspaceExportArtifactRepository(dbFactory),
            storage, Options.Create(new WorkspaceLifecycleOptions()));
        Assert.Equal(1, await recovery.ProcessDueAsync(default));

        await using var verificationDb = dbFactory.CreateDbContext();
        var completed = await verificationDb.WorkspaceExportJobs.SingleAsync(job => job.Id == created.Id);
        var deletion = Assert.Single(verificationDb.WorkspaceExportArtifacts.Where(item => item.Stage == "deleted"));
        Assert.Equal(WorkspaceExportStatuses.Completed, completed.Status);
        Assert.NotNull(losingAttemptBlob);
        Assert.Equal(losingAttemptBlob, deletion.BlobName);
        Assert.NotEqual(completed.BlobName, deletion.BlobName);
        Assert.True(storage.Blobs.ContainsKey(completed.BlobName));
    }

    private static WorkspacePackageExportService CreateService(
        IDbContextFactory<KanbanDbContext> dbFactory,
        RecordingStorage storage,
        int cleanupBatchSize = 50)
    {
        var currentUser = new FixedCurrentUserAccessor();
        return new WorkspacePackageExportService(
            dbFactory,
            currentUser,
            new WorkspaceOwnerAuthorizationService(currentUser),
            storage,
            new AttachmentBlobDeletionQueue(
                dbFactory,
                storage,
                Options.Create(new AttachmentOptions()),
                NullLogger<AttachmentBlobDeletionQueue>.Instance,
                new KanbanTasker.DataAccess.Repositories.Ef.EfAttachmentBlobDeletionRepository(dbFactory)),
            Options.Create(new WorkspaceLifecycleOptions
            {
                ExportBatchSize = 5,
                ExportMaxAttempts = 3,
                ExportRetentionHours = 24,
                ExportDownloadSasMinutes = 15,
                CleanupBatchSize = cleanupBatchSize
            }),
            TimeProvider.System,
            NullLogger<WorkspacePackageExportService>.Instance,
            new KanbanTasker.DataAccess.Repositories.Ef.EfWorkspaceExportAttemptRepository(dbFactory),
            new WorkspaceExportArtifactPublisher(new KanbanTasker.DataAccess.Repositories.Ef.EfWorkspaceExportArtifactRepository(dbFactory), storage));
    }

    private static async Task<(int WorkspaceId, int AttachmentId, string BlobName, byte[] Content)> SeedWorkspaceAsync(IDbContextFactory<KanbanDbContext> dbFactory)
    {
        var content = "workspace attachment"u8.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        await using var db = dbFactory.CreateDbContext();
        var user = CreateUser();
        var workspace = new WorkspaceEntity { Name = "Export me", Slug = "export-me" };
        db.AddRange(user, workspace);
        db.WorkspaceMembers.Add(new WorkspaceMemberEntity
        {
            Workspace = workspace,
            UserProfile = user,
            Role = "Owner"
        });
        var board = new BoardEntity { Workspace = workspace, Name = "Board" };
        db.Boards.Add(board);
        await db.SaveChangesAsync();
        var task = new TaskEntity { BoardId = board.Id, Title = "Task", Category = "Backlog", PositionKey = 1 };
        db.Tasks.Add(task);
        await db.SaveChangesAsync();
        const string blobName = "workspaces/1/attachments/source";
        var attachment = new TaskAttachmentEntity
        {
            WorkspaceId = workspace.Id,
            TaskId = task.Id,
            UploadedByUserProfileId = user.Id,
            FileName = "attachment.txt",
            OriginalFileName = "attachment.txt",
            ContentType = "text/plain",
            SizeBytes = content.Length,
            Sha256 = hash,
            StorageProvider = "azure-blob",
            BlobContainer = "attachments",
            BlobName = blobName,
            UploadStatus = "active",
            ClientUploadId = Guid.NewGuid().ToString("N"),
            CreatedAt = DateTimeOffset.UtcNow,
            CompletedAt = DateTimeOffset.UtcNow
        };
        db.Attachments.Add(attachment);
        await db.SaveChangesAsync();
        return (workspace.Id, attachment.Id, blobName, content);
    }

    private static UserProfileEntity CreateUser() => new()
    {
        Provider = "kanban",
        SubjectId = "profile:test",
        DisplayName = "Owner",
        Email = "owner@example.com"
    };

    private static WorkspaceExportJobEntity CreateCompletedJob(Guid id, string blobName, DateTimeOffset expiresAt) => new()
    {
        Id = id,
        RequestedByUserProfileId = 1,
        Status = WorkspaceExportStatuses.Completed,
        BlobName = blobName,
        NextAttemptAt = expiresAt.AddHours(-1),
        CreatedAt = expiresAt.AddHours(-2),
        UpdatedAt = expiresAt.AddHours(-1),
        CompletedAt = expiresAt.AddHours(-1),
        ExpiresAt = expiresAt
    };

    private sealed class FixedCurrentUserAccessor : ICurrentUserAccessor
    {
        public CurrentUser GetCurrentUser() => new("kanban", "profile:test", "Owner", "owner@example.com", 1);
    }

    private sealed class RecordingStorage(bool isConfigured = true) : IAttachmentStorage, IWorkspaceExportArtifactStorage
    {
        private readonly Dictionary<string, string> contentTypes = [];

        public string ContainerName => isConfigured ? "test-container" : string.Empty;
        public bool IsConfigured => isConfigured;
        public Dictionary<string, byte[]> Blobs { get; } = [];
        public Func<string, Task>? OnWrite { get; set; }

        public void Put(string blobName, byte[] content, string contentType)
        {
            Blobs[blobName] = content;
            contentTypes[blobName] = contentType;
        }

        public Task<AttachmentStorageLink> CreateUploadLinkAsync(string blobName, string contentType, DateTimeOffset expiresAt, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AttachmentStorageLink(new Uri($"https://storage.test/{blobName}?upload"), expiresAt, new Dictionary<string, string>()));

        public Task<AttachmentStorageLink> CreateDownloadLinkAsync(string blobName, DateTimeOffset expiresAt, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AttachmentStorageLink(new Uri($"https://storage.test/{blobName}?download"), expiresAt, new Dictionary<string, string>()));

        public Task<AttachmentStorageProperties> GetPropertiesAsync(string blobName, CancellationToken cancellationToken = default)
        {
            var bytes = Blobs[blobName];
            return Task.FromResult(new AttachmentStorageProperties(bytes.Length, contentTypes[blobName], "test"));
        }

        public Task<AttachmentStorageDownload> OpenReadAsync(string blobName, CancellationToken cancellationToken = default)
        {
            var bytes = Blobs[blobName];
            return Task.FromResult(new AttachmentStorageDownload(new MemoryStream(bytes, writable: false), contentTypes[blobName], bytes.Length));
        }

        public async Task WriteAsync(string blobName, Stream content, string contentType, CancellationToken cancellationToken = default)
        {
            using var memory = new MemoryStream();
            await content.CopyToAsync(memory, cancellationToken);
            Put(blobName, memory.ToArray(), contentType);
            if (OnWrite is not null)
            {
                await OnWrite(blobName);
            }
        }

        public Task DeleteAsync(string blobName, CancellationToken cancellationToken = default)
        {
            Blobs.Remove(blobName);
            return Task.CompletedTask;
        }

        public Task CreateAsync(string blobName, CancellationToken cancellationToken)
        {
            Blobs.Add(blobName, []);
            return Task.CompletedTask;
        }

        public Task AcquireAsync(string blobName, string leaseId, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task RenewAsync(string blobName, string leaseId, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task WriteAsync(string blobName, string leaseId, Stream content, CancellationToken cancellationToken) =>
            WriteAsync(blobName, content, "application/zip", cancellationToken);

        public Task<WorkspaceExportArtifactDeleteResult> DeleteWithNewLeaseAsync(string blobName, CancellationToken cancellationToken) =>
            Task.FromResult(Blobs.Remove(blobName) ? WorkspaceExportArtifactDeleteResult.Deleted
                : WorkspaceExportArtifactDeleteResult.MissingRequiresCreationEvidence);
    }
}
