using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace KanbanTasker.Application.Tests.Workspaces;

public sealed class WorkspaceImportServiceTests
{
    [Fact]
    public async Task Operation_LinkedProviderStillUsesSameProfileReceipt()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var request = Operation();
        var first = await fixture.CreateSubject(new RecordingBillingFeatureGate()).ImportOperationAsync(request);
        await using var db = await fixture.CreateDbContextAsync();
        var profileId = (await db.WorkspaceImportReceipts.SingleAsync()).UserProfileId;
        var linked = fixture.CreateSubject(new RecordingBillingFeatureGate(), new CurrentUser("google", "linked-subject", "Same account", "same@example.test", profileId));
        var retried = await linked.ImportOperationAsync(request);
        Assert.Equal(first.Result.Workspace.Id, retried.Result.Workspace.Id);
        Assert.Equal(1, await db.WorkspaceImportReceipts.CountAsync());
    }

    [Fact]
    public async Task Operation_DeletedBoardStopsRecovery_AccountDeletionRemovesReceipt()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var request = Operation();
        var service = fixture.CreateSubject(new RecordingBillingFeatureGate());
        await service.ImportOperationAsync(request);
        await using var db = await fixture.CreateDbContextAsync();
        db.Boards.Remove(await db.Boards.SingleAsync());
        await db.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<WorkspaceException>(() => service.GetOperationAsync(request.OperationId));
        Assert.Equal(WorkspaceException.ImportTargetUnavailable, error.Code);
        var profileId = (await db.WorkspaceImportReceipts.SingleAsync()).UserProfileId;
        db.UserProfiles.Remove(await db.UserProfiles.SingleAsync(profile => profile.Id == profileId));
        await db.SaveChangesAsync();
        Assert.Empty(await db.WorkspaceImportReceipts.ToListAsync());
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("dangling")]
    [InlineData("missing")]
    [InlineData("null-attachments")]
    [InlineData("recurrence-source")]
    [InlineData("list-recurrence-source")]
    [InlineData("deleted-activity")]
    [InlineData("archived-workspace")]
    public async Task Operation_MalformedGraphFailsBeforePersistence(string failure)
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var request = Operation();
        if (failure == "duplicate") request.Payload.Boards = [request.Payload.Boards[0], request.Payload.Boards[0]];
        if (failure == "dangling") request.Payload.Tasks = [new TaskDto { Id = 42, BoardId = 9999, Title = "Dangling" }];
        if (failure == "missing") request.Payload.Tasks = null!;
        if (failure == "null-attachments") request.Payload.Attachments = null!;
        if (failure == "recurrence-source") request.Payload.Tasks = [new() { Id = 42, BoardId = request.Payload.Boards[0].Id, Title = "Recurring", RecurrenceSourceTaskId = 999 }];
        if (failure == "list-recurrence-source")
        {
            request.Payload.Lists = [new() { Id = 50, Name = "List" }];
            request.Payload.ListItems = [new() { Id = 51, ListId = 50, Title = "Recurring", RecurrenceSourceItemId = 999 }];
        }
        if (failure == "deleted-activity")
        {
            request.Payload.Tasks = [new() { Id = 42, BoardId = request.Payload.Boards[0].Id, Title = "Task" }];
            request.Payload.ActivityEntries = [new() { Id = 43, TaskId = 42, DeletedAt = DateTimeOffset.UtcNow }];
        }
        if (failure == "archived-workspace") request.Payload.Workspace.ArchivedAt = DateTimeOffset.UtcNow;
        var error = await Assert.ThrowsAsync<WorkspaceException>(() => fixture.CreateSubject(new RecordingBillingFeatureGate()).ImportOperationAsync(request));
        Assert.Equal(WorkspaceException.ImportInvalid, error.Code);
        await using var db = await fixture.CreateDbContextAsync();
        Assert.Empty(await db.Boards.ToListAsync());
        Assert.Empty(await db.WorkspaceImportReceipts.ToListAsync());
    }

    [Fact]
    public async Task Operation_DeletedChecklistStepStopsRecoveryWithoutRecreatingIt()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var request = Operation();
        var boardId = request.Payload.Boards[0].Id;
        request.Payload.Tasks = [new() { Id = 41, BoardId = boardId, Title = "Task" }];
        request.Payload.Steps = [new() { Id = 42, TaskId = 41, Title = "Step" }];
        var service = fixture.CreateSubject(new RecordingBillingFeatureGate());
        await service.ImportOperationAsync(request);
        await using var db = await fixture.CreateDbContextAsync();
        db.Steps.Remove(await db.Steps.SingleAsync());
        await db.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<WorkspaceException>(() => service.ImportOperationAsync(request));
        Assert.Equal(WorkspaceException.ImportTargetUnavailable, error.Code);
        Assert.Empty(await db.Steps.ToListAsync());
        Assert.Single(await db.WorkspaceImportReceipts.ToListAsync());
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("{\"workspace\":null,\"mappings\":null}")]
    public async Task Operation_CorruptReceiptReturnsSafeConflict(string json)
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var request = Operation();
        var service = fixture.CreateSubject(new RecordingBillingFeatureGate());
        await service.ImportOperationAsync(request);
        await using var db = await fixture.CreateDbContextAsync();
        (await db.WorkspaceImportReceipts.SingleAsync()).ResultJson = json;
        await db.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<WorkspaceException>(() => service.GetOperationAsync(request.OperationId));
        Assert.Equal(WorkspaceException.ImportReceiptInvalid, error.Code);
        Assert.DoesNotContain(json, error.Message);
    }

    [Fact]
    public async Task Operation_RetryAfterLostResponseReturnsOriginalGraphWithoutRecheckingCreationQuota()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var request = Operation();
        var first = await fixture.CreateSubject(new RecordingBillingFeatureGate()).ImportOperationAsync(request);
        // A new service instance represents a restarted client/API after the first response was lost.
        var gate = new RecordingBillingFeatureGate();
        var retry = await fixture.CreateSubject(gate).ImportOperationAsync(request);
        Assert.Equal(first.Result.Workspace.Id, retry.Result.Workspace.Id);
        Assert.Equal(first.RequestHash, retry.RequestHash);
        Assert.Equal(first.Result.Mappings.Boards[700], retry.Result.Mappings.Boards[700]);
        Assert.Null(gate.CurrentBoardCount);
        await using var db = await fixture.CreateDbContextAsync();
        Assert.Equal(1, await db.Boards.CountAsync());
        Assert.Equal(1, await db.WorkspaceImportReceipts.CountAsync());
        var recovered = await fixture.CreateSubject(gate).GetOperationAsync(request.OperationId);
        Assert.NotNull(recovered);
        Assert.Equal(first.RequestHash, recovered.RequestHash);
        Assert.Equal(first.Result.Workspace.Id, recovered.Result.Workspace.Id);
    }

    [Fact]
    public async Task Operation_ChangedPayloadConflictsWithoutCreatingAnotherBoard()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var service = fixture.CreateSubject(new RecordingBillingFeatureGate());
        var request = Operation();
        await service.ImportOperationAsync(request);
        request.Payload.Workspace.Name = "Changed after interruption";
        var error = await Assert.ThrowsAsync<WorkspaceException>(() => service.ImportOperationAsync(request));
        Assert.Equal(WorkspaceException.ImportPayloadConflict, error.Code);
        await using var db = await fixture.CreateDbContextAsync();
        Assert.Equal(1, await db.Boards.CountAsync());
        Assert.Equal(1, await db.WorkspaceImportReceipts.CountAsync());
    }

    [Fact]
    public async Task Operation_ForeignAccountCannotReadReceipt()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var request = Operation();
        await fixture.CreateSubject(new RecordingBillingFeatureGate()).ImportOperationAsync(request);
        await using var db = await fixture.CreateDbContextAsync();
        var other = new UserProfileEntity { Provider = "test", SubjectId = "other", DisplayName = "Other", Email = "other@example.test" };
        db.UserProfiles.Add(other);
        await db.SaveChangesAsync();
        var service = fixture.CreateSubject(new RecordingBillingFeatureGate(), new CurrentUser("test", "other", "Other", "other@example.test", other.Id));
        Assert.Null(await service.GetOperationAsync(request.OperationId));
    }

    [Fact]
    public async Task Operation_DeletedWorkspaceRetainsReceiptAndCannotBeRecreated()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var service = fixture.CreateSubject(new RecordingBillingFeatureGate());
        var request = Operation();
        var response = await service.ImportOperationAsync(request);
        await using var db = await fixture.CreateDbContextAsync();
        db.Workspaces.Remove(await db.Workspaces.SingleAsync(row => row.Id == response.Result.Workspace.Id));
        await db.SaveChangesAsync();
        Assert.Equal(1, await db.WorkspaceImportReceipts.CountAsync());
        var error = await Assert.ThrowsAsync<WorkspaceException>(() => service.ImportOperationAsync(request));
        Assert.Equal(WorkspaceException.ImportTargetUnavailable, error.Code);
        Assert.Equal(0, await db.Workspaces.CountAsync());
    }

    [Fact]
    public async Task Operation_EmptyIdCannotMutateData()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var error = await Assert.ThrowsAsync<WorkspaceException>(() => fixture.CreateSubject(new RecordingBillingFeatureGate())
            .ImportOperationAsync(Operation() with { OperationId = Guid.Empty }));
        Assert.Equal(WorkspaceException.ImportInvalid, error.Code);
        await using var db = await fixture.CreateDbContextAsync();
        Assert.Equal(0, await db.WorkspaceImportReceipts.CountAsync());
        Assert.Equal(0, await db.Boards.CountAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Operation_AfterMobileProvisioningReusesOnlyAnEmptyWorkspaceAndSurvivesRetry(bool populated)
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var mobileId = fixture.EmptyWorkspaceId;
        string originalName;
        await using (var mobile = await fixture.CreateDbContextAsync())
        {
            originalName = (await mobile.Workspaces.SingleAsync()).Name;
            if (populated)
            {
                mobile.Boards.Add(new BoardEntity { WorkspaceId = mobileId, Name = "Mobile board" });
                await mobile.SaveChangesAsync();
            }
        }

        var gate = new RecordingBillingFeatureGate();
        var request = Operation();
        var imported = await fixture.CreateSubject(gate).ImportOperationAsync(request);
        var retry = await fixture.CreateSubject(new RecordingBillingFeatureGate()).ImportOperationAsync(request);
        var importedId = imported.Result.Workspace.Id;
        Assert.Equal(importedId, retry.Result.Workspace.Id);
        Assert.Equal(populated ? 1 : 0, gate.IncomingWorkspaceCount);
        Assert.Equal(!populated, importedId == mobileId);

        await using var db = await fixture.CreateDbContextAsync();
        Assert.Equal(1, await db.WorkspaceImportReceipts.CountAsync());
        Assert.Equal(populated ? 2 : 1, await db.Workspaces.CountAsync());
        Assert.Equal(importedId, (await db.Boards.SingleAsync(b => b.Name == "Disposable board")).WorkspaceId);
        if (populated)
        {
            Assert.Equal(originalName, (await db.Workspaces.SingleAsync(w => w.Id == mobileId)).Name);
            Assert.Equal("Mobile board", (await db.Boards.SingleAsync(b => b.WorkspaceId == mobileId)).Name);
        }
    }

    private static WorkspaceImportOperationRequestDto Operation() => new(Guid.NewGuid(), new WorkspaceImportRequestDto
    {
        Workspace = new WorkspaceDto { Id = 500, Name = "Disposable import operation" },
        Boards = [new BoardDto { Id = 700, Name = "Disposable board" }]
    });

    [Fact]
    public async Task ImportAsync_ReusesEmptyProvisionedWorkspaceForFreeCloudMigration()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var gate = new RecordingBillingFeatureGate();
        var subject = fixture.CreateSubject(gate);

        var response = await subject.ImportAsync(new WorkspaceImportRequestDto
        {
            Workspace = new WorkspaceDto
            {
                Id = 500,
                Name = "Local workspace",
                Description = "Migrated from local mode"
            },
            Boards =
            [
                new BoardDto
                {
                    Id = 700,
                    Name = "Local board"
                }
            ]
        });

        Assert.Equal(fixture.EmptyWorkspaceId, response.Workspace.Id);
        Assert.Equal(0, gate.IncomingWorkspaceCount);

        await using var db = await fixture.CreateDbContextAsync();
        var workspaces = await db.Workspaces.OrderBy(item => item.Id).ToListAsync();
        Assert.Single(workspaces);
        Assert.Equal("Local workspace", workspaces[0].Name);
        Assert.Equal("Migrated from local mode", workspaces[0].Description);
        Assert.Equal(1, await db.Boards.CountAsync());
    }

    [Fact]
    public async Task ImportAsync_ImportsTaskActivityEntriesWithMappedTaskIds()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var subject = fixture.CreateSubject(new RecordingBillingFeatureGate());
        var createdAt = DateTimeOffset.Parse("2026-07-05T03:30:00Z");
        var updatedAt = DateTimeOffset.Parse("2026-07-05T03:45:00Z");

        var response = await subject.ImportAsync(new WorkspaceImportRequestDto
        {
            Workspace = new WorkspaceDto
            {
                Id = 500,
                Name = "Local workspace"
            },
            Boards =
            [
                new BoardDto
                {
                    Id = 700,
                    Name = "Local board"
                }
            ],
            Tasks =
            [
                new TaskDto
                {
                    Id = 800,
                    BoardId = 700,
                    Title = "Task with updates",
                    Category = "Open",
                    PositionKey = 1,
                    ColorKey = "None"
                }
            ],
            ActivityEntries =
            [
                new TaskActivityEntryDto
                {
                    Id = 900,
                    TaskId = 800,
                    AuthorUserProfileId = 12345,
                    Body = "Checked in on this task.",
                    AuthorDisplayName = "You",
                    CreatedAt = createdAt,
                    UpdatedAt = updatedAt
                }
            ]
        });

        Assert.Equal(1, response.Counts.ActivityEntries);
        Assert.True(response.Mappings.Tasks.TryGetValue(800, out var mappedTaskId));
        Assert.True(response.Mappings.ActivityEntries.TryGetValue(900, out var mappedActivityId));

        await using var db = await fixture.CreateDbContextAsync();
        var activity = await db.TaskActivityEntries.SingleAsync();
        Assert.Equal(mappedActivityId, activity.Id);
        Assert.Equal(mappedTaskId, activity.TaskId);
        Assert.Equal("Checked in on this task.", activity.Body);
        Assert.Equal("You", activity.AuthorDisplayName);
        Assert.Null(activity.AuthorUserProfileId);
        Assert.Null(activity.DeletedAt);
        Assert.Equal(createdAt, activity.CreatedAt);
        Assert.Equal(updatedAt, activity.UpdatedAt);
    }

    [Fact]
    public async Task ImportAsync_UsesSessionUserProfileIdInsteadOfCreatingKanbanSessionUser()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var sessionUser = new CurrentUser(
            "KanbanSession",
            fixture.UserProfileId.ToString(),
            "User One",
            "user@example.com",
            fixture.UserProfileId);
        var subject = fixture.CreateSubject(new RecordingBillingFeatureGate(), sessionUser);

        var response = await subject.ImportAsync(new WorkspaceImportRequestDto
        {
            Workspace = new WorkspaceDto
            {
                Id = 500,
                Name = "Local workspace"
            },
            Boards =
            [
                new BoardDto
                {
                    Id = 700,
                    Name = "Local board"
                }
            ]
        });

        Assert.Equal(fixture.EmptyWorkspaceId, response.Workspace.Id);

        await using var db = await fixture.CreateDbContextAsync();
        Assert.Equal(1, await db.UserProfiles.CountAsync());
        Assert.False(await db.UserProfiles.AnyAsync(user => user.Provider == "KanbanSession"));

        var member = await db.WorkspaceMembers.SingleAsync(member => member.WorkspaceId == response.Workspace.Id);
        Assert.Equal(fixture.UserProfileId, member.UserProfileId);
        Assert.Equal(1, await db.Boards.CountAsync(board => board.WorkspaceId == response.Workspace.Id));
    }

    [Fact]
    public async Task ImportAsync_CountsOnlyCurrentContentWithActiveParents()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        await using (var db = await fixture.CreateDbContextAsync())
        {
            var activeBoard = new BoardEntity { WorkspaceId = fixture.EmptyWorkspaceId, Name = "Active board" };
            var activeList = new TaskListEntity { WorkspaceId = fixture.EmptyWorkspaceId, Name = "Active list" };
            var archivedWorkspace = new WorkspaceEntity
            {
                Name = "Archived workspace",
                Slug = "archived-workspace",
                ArchivedAt = DateTimeOffset.UtcNow
            };
            db.AddRange(activeBoard, activeList, archivedWorkspace);
            await db.SaveChangesAsync();

            db.WorkspaceMembers.Add(new WorkspaceMemberEntity
            {
                WorkspaceId = archivedWorkspace.Id,
                UserProfileId = fixture.UserProfileId,
                Role = "Owner"
            });
            var hiddenBoard = new BoardEntity { WorkspaceId = archivedWorkspace.Id, Name = "Hidden board" };
            var hiddenList = new TaskListEntity { WorkspaceId = archivedWorkspace.Id, Name = "Hidden list" };
            db.AddRange(hiddenBoard, hiddenList);
            await db.SaveChangesAsync();

            db.Tasks.AddRange(
                new TaskEntity { BoardId = activeBoard.Id, Title = "Counted", Category = "Open", FinishedAt = DateTimeOffset.UtcNow },
                new TaskEntity { BoardId = hiddenBoard.Id, Title = "Hidden", Category = "Open" });
            db.ListItems.AddRange(
                new TaskListItemEntity { ListId = activeList.Id, Title = "Counted" },
                new TaskListItemEntity { ListId = hiddenList.Id, Title = "Hidden" });
            await db.SaveChangesAsync();
        }

        var gate = new RecordingBillingFeatureGate();
        var subject = fixture.CreateSubject(gate);

        await subject.ImportAsync(new WorkspaceImportRequestDto
        {
            Workspace = new WorkspaceDto { Id = 500, Name = "Imported workspace" }
        });

        Assert.Equal(1, gate.CurrentWorkspaceCount);
        Assert.Equal(1, gate.CurrentBoardCount);
        Assert.Equal(1, gate.CurrentTaskCount);
        Assert.Equal(1, gate.CurrentListCount);
        Assert.Equal(1, gate.CurrentListItemCount);
    }

    [Fact]
    public async Task ImportAsync_CountsOnlyIncomingContentWithActiveParents()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var gate = new RecordingBillingFeatureGate();
        var subject = fixture.CreateSubject(gate);

        await subject.ImportAsync(new WorkspaceImportRequestDto
        {
            Workspace = new WorkspaceDto { Id = 500, Name = "Imported workspace" },
            Boards =
            [
                new BoardDto { Id = 10, Name = "Active board" },
                new BoardDto { Id = 11, Name = "Archived board", ArchivedAt = DateTimeOffset.UtcNow }
            ],
            Tasks =
            [
                new TaskDto { Id = 20, BoardId = 10, Title = "Active task" },
                new TaskDto { Id = 21, BoardId = 10, Title = "Completed task", FinishedAt = DateTimeOffset.UtcNow },
                new TaskDto { Id = 22, BoardId = 10, Title = "Archived task", IsArchived = true },
                new TaskDto { Id = 23, BoardId = 11, Title = "Hidden task" },
                new TaskDto { Id = 24, BoardId = 999, Title = "Missing parent" }
            ],
            Lists =
            [
                new TaskListDto { Id = 30, Name = "Active list" },
                new TaskListDto { Id = 31, Name = "Archived list", ArchivedAt = DateTimeOffset.UtcNow }
            ],
            ListItems =
            [
                new TaskListItemDto { Id = 40, ListId = 30, Title = "Active item" },
                new TaskListItemDto { Id = 41, ListId = 30, Title = "Completed item", IsCompleted = true },
                new TaskListItemDto { Id = 42, ListId = 30, Title = "Archived item", ArchivedAt = DateTimeOffset.UtcNow },
                new TaskListItemDto { Id = 43, ListId = 31, Title = "Hidden item" },
                new TaskListItemDto { Id = 44, ListId = 999, Title = "Missing parent" }
            ]
        });

        Assert.Equal(1, gate.IncomingBoardCount);
        Assert.Equal(2, gate.IncomingTaskCount);
        Assert.Equal(1, gate.IncomingListCount);
        Assert.Equal(2, gate.IncomingListItemCount);
    }

    [Fact]
    public async Task ImportAsync_ArchivedWorkspaceContributesNoIncomingUsage()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var gate = new RecordingBillingFeatureGate();
        var subject = fixture.CreateSubject(gate);

        await subject.ImportAsync(new WorkspaceImportRequestDto
        {
            Workspace = new WorkspaceDto
            {
                Id = 500,
                Name = "Archived import",
                ArchivedAt = DateTimeOffset.UtcNow
            },
            Boards = [new BoardDto { Id = 10, Name = "Board" }],
            Tasks = [new TaskDto { Id = 20, BoardId = 10, Title = "Task" }],
            Lists = [new TaskListDto { Id = 30, Name = "List" }],
            ListItems = [new TaskListItemDto { Id = 40, ListId = 30, Title = "Item" }]
        });

        Assert.Equal(0, gate.IncomingWorkspaceCount);
        Assert.Equal(0, gate.IncomingBoardCount);
        Assert.Equal(0, gate.IncomingTaskCount);
        Assert.Equal(0, gate.IncomingListCount);
        Assert.Equal(0, gate.IncomingListItemCount);
    }

    [Fact]
    public async Task ImportAsync_RepairsBlankBoardNamesForBackwardCompatibility()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var subject = fixture.CreateSubject(new RecordingBillingFeatureGate());

        var response = await subject.ImportAsync(new WorkspaceImportRequestDto
        {
            Workspace = new WorkspaceDto { Id = 500, Name = "Imported workspace" },
            Boards = [new BoardDto { Id = 10, Name = "   " }]
        });

        await using var db = await fixture.CreateDbContextAsync();
        var board = await db.Boards.SingleAsync(item => item.WorkspaceId == response.Workspace.Id);
        Assert.Equal(BoardInputPolicy.UntitledBoardName, board.Name);
    }

    [Fact]
    public async Task ImportAsync_RejectsOverlengthBoardNamesBeforeQuotaOrMutation()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var gate = new RecordingBillingFeatureGate();
        var subject = fixture.CreateSubject(gate);

        var exception = await Assert.ThrowsAsync<WorkspaceException>(() => subject.ImportAsync(new WorkspaceImportRequestDto
        {
            Workspace = new WorkspaceDto { Id = 500, Name = "Imported workspace" },
            Boards = [new BoardDto { Id = 10, Name = new string('n', BoardInputPolicy.MaximumNameLength + 1) }]
        }));

        Assert.Equal(WorkspaceException.ImportInvalid, exception.Code);
        Assert.Null(gate.IncomingBoardCount);
        await using var db = await fixture.CreateDbContextAsync();
        Assert.Empty(await db.Boards.ToListAsync());
    }

    [Fact]
    public async Task SeparateEmptyWorkspaceOperations_DoNotReuseAnAlreadyReceiptedTarget()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var subject = fixture.CreateSubject(new RecordingBillingFeatureGate());
        var first = await subject.ImportOperationAsync(new(Guid.NewGuid(), new()
        {
            Workspace = new() { Id = 501, Name = "First empty preserved workspace" }
        }));
        var second = await subject.ImportOperationAsync(new(Guid.NewGuid(), new()
        {
            Workspace = new() { Id = 502, Name = "Second empty preserved workspace" }
        }));
        Assert.NotEqual(first.Result.Workspace.Id, second.Result.Workspace.Id);
        await using var db = await fixture.CreateDbContextAsync();
        Assert.Equal("First empty preserved workspace", (await db.Workspaces.SingleAsync(item => item.Id == first.Result.Workspace.Id)).Name);
        Assert.Equal(2, await db.WorkspaceImportReceipts.CountAsync());
    }

    [Fact]
    public async Task UncappedAttachmentsPreserveLargeImportsWithoutAPlanQuota()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var (preflight, storage) = fixture.AttachmentPolicy(file: 0, account: 0);
        const long size = 160L * 1024 * 1024;
        var usage = await storage.GetUsageAsync(fixture.UserProfileId, "local");
        Assert.True(usage.AttachmentsEnabled);
        Assert.Equal(0, usage.LimitBytes);
        Assert.Equal(0, usage.PercentUsed);
        await storage.EnsureUploadAllowedAsync(fixture.UserProfileId, "local", size);
        var result = await preflight.CheckAsync(new([Preserved(size)]), default);
        Assert.Equal(size, result.AdditionalBytes);
        Assert.Equal(AttachmentStorageLimits.MaxTransferBytes, result.AvailableBytes);
        var oversized = Enumerable.Range(0, 1025)
            .Select(i => Preserved(AttachmentStorageLimits.MaxTransferBytes) with { ClientUploadId = $"test-{i}" }).ToArray();
        var error = await Assert.ThrowsAsync<WorkspaceException>(() => preflight.CheckAsync(new(oversized), default));
        Assert.Equal(WorkspaceException.ImportInvalid, error.Code);
    }

    [Fact]
    public async Task IndependentImportChecksSharedLimitWithoutDisclosingOtherAccountsCapacity()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var (preflight, _) = fixture.AttachmentPolicy(file: 0, account: 200, installation: 100);
        var admitted = await preflight.CheckAsync(new([Preserved(100)]), default);
        Assert.Equal(200, admitted.AvailableBytes);
        var error = await Assert.ThrowsAsync<WorkspaceException>(() => preflight.CheckAsync(
            new([Preserved(50), Preserved(51) with { ClientUploadId = "second" }]), default));
        Assert.Equal("workspace_import_storage_unavailable", error.Code);
    }

    [Fact]
    public async Task IndependentImportChecksCumulativeUnreservedBytesBeforeWritingAnyRecords()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var (preflight, _) = fixture.AttachmentPolicy(file: 0, account: 0, installation: 100);
        var first = await preflight.CheckAsync(new([Preserved(60)]), default);
        var next = new WorkspaceImportAttachmentsRequestDto([Preserved(40) with { ClientUploadId = "second" }])
        {
            PriorUnreservedBytes = first.AdditionalBytes
        };
        var accepted = await preflight.CheckAsync(next, default);
        Assert.Equal(40, accepted.AdditionalBytes); // The client adds this to 60 exactly once.
        Assert.Equal(AttachmentStorageLimits.MaxTransferBytes, accepted.AvailableBytes);
        var denied = await Assert.ThrowsAsync<WorkspaceException>(() =>
            preflight.CheckAsync(next with { PriorUnreservedBytes = 61 }, default));
        Assert.Equal("workspace_import_storage_unavailable", denied.Code);
        foreach (var invalid in new[] { -1L, long.MaxValue })
        {
            var error = await Assert.ThrowsAsync<WorkspaceException>(() =>
                preflight.CheckAsync(next with { PriorUnreservedBytes = invalid }, default));
            Assert.Equal(WorkspaceException.ImportInvalid, error.Code);
        }
        var defaults = new WorkspaceImportAttachmentsRequestDto([Preserved(60)]);
        Assert.DoesNotContain("PriorUnreservedBytes", System.Text.Json.JsonSerializer.Serialize(defaults));
    }

    [Fact]
    public async Task IndependentImportChecksFileAccountAndFeaturePolicy()
    {
        await using var fixture = await WorkspaceImportFixture.CreateAsync();
        var (file, _) = fixture.AttachmentPolicy(file: 100, account: 0);
        await file.CheckAsync(new([Preserved(100)]), default);
        await Assert.ThrowsAsync<WorkspaceException>(() => file.CheckAsync(new([Preserved(101)]), default));

        var (account, storage) = fixture.AttachmentPolicy(file: 0, account: 200);
        await storage.EnsureUploadAllowedAsync(fixture.UserProfileId, "local", 200);
        var failure = await Assert.ThrowsAsync<AttachmentOperationException>(() =>
            storage.EnsureUploadAllowedAsync(fixture.UserProfileId, "local", 201));
        Assert.Equal("quota_exceeded", failure.Code);
        await Assert.ThrowsAsync<WorkspaceException>(() => account.CheckAsync(new([Preserved(201)]), default));

        var (disabled, denied) = fixture.AttachmentPolicy(file: 0, account: 0, enabled: false);
        await Assert.ThrowsAsync<BillingFeatureDeniedException>(() => disabled.CheckAsync(new([Preserved(0)]), default));
        await Assert.ThrowsAsync<AttachmentOperationException>(() =>
            denied.EnsureUploadAllowedAsync(fixture.UserProfileId, "local", 0));
    }

    private static WorkspaceImportAttachmentDto Preserved(long size) =>
        new("test-upload", "preserved.bin", "application/octet-stream", size, new string('a', 64));

    private sealed class WorkspaceImportFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly TestDbContextFactory _factory;
        private readonly CurrentUser _currentUser;

        private WorkspaceImportFixture(
            SqliteConnection connection,
            TestDbContextFactory factory,
            CurrentUser currentUser,
            int emptyWorkspaceId)
        {
            _connection = connection;
            _factory = factory;
            _currentUser = currentUser;
            EmptyWorkspaceId = emptyWorkspaceId;
            UserProfileId = currentUser.UserProfileId ?? throw new InvalidOperationException("Fixture current user must have a profile id.");
        }

        public int EmptyWorkspaceId { get; }

        public int UserProfileId { get; }

        public (WorkspaceImportAttachmentPreflight, AttachmentStorageUsageService) AttachmentPolicy(
            long file, long account, bool enabled = true, long installation = 0)
        {
            var options = new AttachmentOptions();
            options.ApplyIndependentLimits(file, account, installation);
            var policy = new BillingFeatureGate(new NullBillingGateway(new(false, enabled, 0, account, file)));
            var storage = new AttachmentStorageUsageService(_factory, policy, Options.Create(options));
            var repository = new KanbanTasker.DataAccess.Repositories.Ef.EfWorkspaceImportRepository(
                _factory, new KanbanTasker.DataAccess.Repositories.Ef.PostgresWorkspaceImportBatchWriter());
            return (new WorkspaceImportAttachmentPreflight(repository, new FixedCurrentUserAccessor(_currentUser),
                storage, Options.Create(options)), storage);
        }

        public WorkspaceImportService CreateSubject(IBillingFeatureGate billingFeatureGate, CurrentUser? currentUser = null) =>
            new(new KanbanTasker.DataAccess.Repositories.Ef.EfWorkspaceImportRepository(_factory, new KanbanTasker.DataAccess.Repositories.Ef.PostgresWorkspaceImportBatchWriter()), new FixedCurrentUserAccessor(currentUser ?? _currentUser), billingFeatureGate);

        public ValueTask<KanbanDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            _factory.CreateDbContextAsync(cancellationToken);

        public static async Task<WorkspaceImportFixture> CreateAsync()
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<KanbanDbContext>()
                .UseSqlite(connection)
                .Options;
            var factory = new TestDbContextFactory(options);
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.EnsureCreatedAsync();

            var user = new UserProfileEntity
            {
                Provider = "MicrosoftEntra",
                SubjectId = "user-1",
                DisplayName = "User One",
                Email = "user@example.com"
            };
            var workspace = new WorkspaceEntity
            {
                Name = "User One's Workspace",
                Slug = "workspace-user-one"
            };
            db.UserProfiles.Add(user);
            db.Workspaces.Add(workspace);
            await db.SaveChangesAsync();

            db.WorkspaceMembers.Add(new WorkspaceMemberEntity
            {
                WorkspaceId = workspace.Id,
                UserProfileId = user.Id,
                Role = "Owner"
            });
            await db.SaveChangesAsync();

            return new WorkspaceImportFixture(
                connection,
                factory,
                new CurrentUser(user.Provider, user.SubjectId, user.DisplayName, user.Email, user.Id),
                workspace.Id);
        }

        public ValueTask DisposeAsync() => _connection.DisposeAsync();
    }

    private sealed class TestDbContextFactory(DbContextOptions<KanbanDbContext> options) : IDbContextFactory<KanbanDbContext>
    {
        public KanbanDbContext CreateDbContext() => new(options);

        public ValueTask<KanbanDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(CreateDbContext());
    }

    private sealed class FixedCurrentUserAccessor(CurrentUser currentUser) : ICurrentUserAccessor
    {
        public CurrentUser GetCurrentUser() => currentUser;
    }

    private sealed class RecordingBillingFeatureGate : IBillingFeatureGate
    {
        public int? CurrentWorkspaceCount { get; private set; }
        public int? CurrentBoardCount { get; private set; }
        public int? CurrentTaskCount { get; private set; }
        public int? CurrentListCount { get; private set; }
        public int? CurrentListItemCount { get; private set; }
        public int? IncomingWorkspaceCount { get; private set; }
        public int? IncomingBoardCount { get; private set; }
        public int? IncomingTaskCount { get; private set; }
        public int? IncomingListCount { get; private set; }
        public int? IncomingListItemCount { get; private set; }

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
            CancellationToken cancellationToken = default)
        {
            CurrentWorkspaceCount = currentWorkspaceCount;
            CurrentBoardCount = currentBoardCount;
            CurrentTaskCount = currentTaskCount;
            CurrentListCount = currentListCount;
            CurrentListItemCount = currentListItemCount;
            IncomingWorkspaceCount = incomingWorkspaceCount;
            IncomingBoardCount = incomingBoardCount;
            IncomingTaskCount = incomingTaskCount;
            IncomingListCount = incomingListCount;
            IncomingListItemCount = incomingListItemCount;
            return Task.CompletedTask;
        }

        public Task EnsureAiAssistantAllowedAsync(string accountId, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task EnsureWorkspaceCreationAllowedAsync(string accountId, int currentWorkspaceCount, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<WorkspaceCreationPolicy> GetWorkspaceCreationPolicyAsync(string accountId, CancellationToken cancellationToken = default) =>
            Task.FromResult(WorkspaceCreationPolicy.Unlimited);

        public Task EnsureBoardCreationAllowedAsync(string accountId, int currentBoardCount, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task EnsureTaskCreationAllowedAsync(string accountId, int currentTaskCount, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task EnsureListCreationAllowedAsync(string accountId, int currentListCount, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task EnsureListItemCreationAllowedAsync(string accountId, int currentListItemCount, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task EnsureWorkspaceAccessAllowedAsync(string accountId, CancellationToken cancellationToken = default, bool forceRefresh = false) => Task.CompletedTask;

        public Task EnsureMicrosoftTodoAllowedAsync(string accountId, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<AttachmentStoragePolicy> GetAttachmentStoragePolicyAsync(string accountId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AttachmentStoragePolicy(true, null, false));
    }
}
