using System.Text.Json;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Ai;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Kanban;
using KanbanTasker.Application.Notifications;
using KanbanTasker.Application.Paging;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Ef;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KanbanTasker.Application.Tests.Kanban;

public sealed partial class WorkspaceKanbanServiceMoveTests
{
    [Fact]
    public async Task FreeQuotas_ThreeBoardsAndSeventyFiveTasksAreShared_NotPerBoard()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject(new LimitedTaskBillingFeatureGate(75, 3));
        var second = await subject.SaveBoardAsync(new BoardDto { Name = "Second" });
        var third = await subject.SaveBoardAsync(new BoardDto { Name = "Third" });
        await Assert.ThrowsAsync<BillingFeatureDeniedException>(() => subject.SaveBoardAsync(new BoardDto { Name = "Fourth" }));
        var secondColumn = (await subject.GetColumnsAsync(second.Id))[0].ColumnName;
        var thirdColumn = (await subject.GetColumnsAsync(third.Id))[0].ColumnName;
        // The fixture starts with six tasks on the first board. End at 50 / 20 / 5.
        foreach (var (boardId, category, count) in new[] { (fixture.BoardId, "A", 44), (second.Id, secondColumn, 20), (third.Id, thirdColumn, 5) })
            for (var index = 0; index < count; index++)
                await subject.SaveTaskAsync(new TaskDto { BoardId = boardId, Category = category, Title = $"Boundary {boardId}-{index}" });
        await Assert.ThrowsAsync<BillingFeatureDeniedException>(() => subject.SaveTaskAsync(new TaskDto { BoardId = third.Id, Category = thirdColumn, Title = "Task 76" }));
        Assert.Equal(75, await fixture.GetTotalTaskCountAsync());
    }

    [Fact]
    public async Task CompletedTaskStillCounts_ArchiveReleasesSlot_RestoreRechecksCapacity()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject(new LimitedTaskBillingFeatureGate(6));
        var existing = await fixture.GetTaskByTitleAsync("A0");
        var task = (await subject.GetTaskAsync(existing.Id))!;
        task.FinishedAt = DateTimeOffset.UtcNow;
        await subject.SaveTaskAsync(task);
        await Assert.ThrowsAsync<BillingFeatureDeniedException>(() => subject.SaveTaskAsync(new TaskDto { BoardId = fixture.BoardId, Category = "A", Title = "No completed capacity" }));
        task.IsArchived = true;
        task.ArchivedAt = DateTimeOffset.UtcNow;
        await subject.SaveTaskAsync(task);
        await subject.SaveTaskAsync(new TaskDto { BoardId = fixture.BoardId, Category = "A", Title = "Replacement" });
        task.IsArchived = false;
        task.ArchivedAt = null;
        await Assert.ThrowsAsync<BillingFeatureDeniedException>(() => subject.SaveTaskAsync(task));
        Assert.True((await fixture.GetTaskByTitleAsync("A0")).IsArchived);
    }

    [Fact]
    public async Task BoardRestorationChecksAllReactivatedTasks_AndRollsBackOnDenial()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject(new LimitedTaskBillingFeatureGate(6, 3));
        var archived = new BoardDto { Id = fixture.BoardId, Name = "Archived", ArchivedAt = DateTimeOffset.UtcNow };
        await subject.SaveBoardAsync(archived);
        var active = await subject.SaveBoardAsync(new BoardDto { Name = "Active" });
        var category = (await subject.GetColumnsAsync(active.Id))[0].ColumnName;
        await subject.SaveTaskAsync(new TaskDto { BoardId = active.Id, Category = category, Title = "Uses freed capacity" });
        archived.ArchivedAt = null;
        await Assert.ThrowsAsync<BillingFeatureDeniedException>(() => subject.SaveBoardAsync(archived));
        Assert.NotNull(await fixture.GetBoardArchiveDateAsync(fixture.BoardId));
    }

    [Fact]
    public async Task TagCatalog_ReconcilesRenamesAndDeletesAcrossTasksAndListItems()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        await fixture.AddTaskAndListItemTagsAsync();
        var subject = fixture.CreateSubject();

        var catalog = await subject.GetTagsAsync();
        Assert.Contains(catalog, tag => tag.Name == "TaskOnly");
        Assert.Contains(catalog, tag => tag.Name == "ListOnly");
        var shared = Assert.Single(
            catalog,
            tag => tag.Name.Equals("Shared", StringComparison.OrdinalIgnoreCase));

        shared.Name = "Renamed";
        await subject.SaveTagAsync(shared);
        Assert.Equal("Renamed,TaskOnly", await fixture.GetTaskTagsAsync("A0"));
        Assert.Equal("Renamed,ListOnly", await fixture.GetListItemTagsAsync());

        await subject.DeleteTagAsync(shared.Id, removeFromTasks: true);
        Assert.Equal("TaskOnly", await fixture.GetTaskTagsAsync("A0"));
        Assert.Equal("ListOnly", await fixture.GetListItemTagsAsync());
    }

    [Fact]
    public async Task SaveBoardAsync_RejectsBlankNameBeforeQuotaOrMutation()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var gate = new RecordingBoardBillingFeatureGate();
        var subject = fixture.CreateSubject(gate);

        var exception = await Assert.ThrowsAsync<BoardValidationException>(() => subject.SaveBoardAsync(new BoardDto
        {
            WorkspaceId = fixture.WorkspaceId,
            Name = "   "
        }));

        Assert.Equal("board_name_required", exception.Code);
        Assert.Equal(0, gate.BoardCreationChecks);
        Assert.Equal(1, await fixture.GetBoardCountAsync());
    }

    [Fact]
    public async Task SaveBoardAsync_NormalizesNameAndDescriptionBeforePersistence()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();

        var saved = await subject.SaveBoardAsync(new BoardDto
        {
            WorkspaceId = fixture.WorkspaceId,
            Name = "  Roadmap  ",
            Notes = "  Quarterly planning  "
        });

        Assert.Equal("Roadmap", saved.Name);
        Assert.Equal("Quarterly planning", saved.Notes);
    }

    [Theory]
    [InlineData("A1", null, "A3", "A0,A2,A3,A1")]
    [InlineData("A2", "A1", "A0", "A0,A2,A1,A3")]
    public async Task MoveTaskAsync_MovesAfterNeighborInSameColumn(
        string title,
        string? beforeTitle,
        string afterTitle,
        string expectedTitles)
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var task = await fixture.GetTaskByTitleAsync(title);
        var beforeTask = beforeTitle == null ? null : await fixture.GetTaskByTitleAsync(beforeTitle);
        var afterTask = await fixture.GetTaskByTitleAsync(afterTitle);

        await subject.MoveTaskAsync(fixture.WorkspaceId, task.Id, new MoveTaskRequestDto
        {
            Category = "A",
            BeforeTaskId = beforeTask?.Id,
            AfterTaskId = afterTask.Id
        });

        Assert.Equal(expectedTitles.Split(','), await fixture.GetColumnTitlesAsync("A"));
        await fixture.AssertStrictlyIncreasingPositionKeysAsync("A");
    }

    [Theory]
    [InlineData("A1", "B", "B0", null, "A1,B0,B1")]
    [InlineData("A1", "B", "B1", "B0", "B0,A1,B1")]
    [InlineData("A1", "B", null, "B1", "B0,B1,A1")]
    [InlineData("A1", "Empty", null, null, "A1")]
    public async Task MoveTaskAsync_MovesAcrossColumnsByNeighbors(
        string title,
        string targetCategory,
        string? beforeTitle,
        string? afterTitle,
        string expectedTargetTitles)
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var task = await fixture.GetTaskByTitleAsync(title);
        var beforeTask = beforeTitle == null ? null : await fixture.GetTaskByTitleAsync(beforeTitle);
        var afterTask = afterTitle == null ? null : await fixture.GetTaskByTitleAsync(afterTitle);

        if (targetCategory == "Empty")
            await subject.SaveColumnAsync(new ColumnDto { BoardId = fixture.BoardId, ColumnName = "Empty" });

        await subject.MoveTaskAsync(fixture.WorkspaceId, task.Id, new MoveTaskRequestDto
        {
            Category = targetCategory,
            BeforeTaskId = beforeTask?.Id,
            AfterTaskId = afterTask?.Id
        });

        Assert.Equal(["A0", "A2", "A3"], await fixture.GetColumnTitlesAsync("A"));
        Assert.Equal(expectedTargetTitles.Split(','), await fixture.GetColumnTitlesAsync(targetCategory));
        await fixture.AssertStrictlyIncreasingPositionKeysAsync(targetCategory);
    }

    [Fact]
    public async Task MoveTaskAsync_RebalancesWhenNoPositionSpaceExists()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync(tightPositions: true);
        var subject = fixture.CreateSubject();
        var moved = await fixture.GetTaskByTitleAsync("A3");
        var before = await fixture.GetTaskByTitleAsync("A1");
        var after = await fixture.GetTaskByTitleAsync("A0");

        var result = await subject.MoveTaskAsync(fixture.WorkspaceId, moved.Id, new MoveTaskRequestDto
        {
            Category = "A",
            BeforeTaskId = before.Id,
            AfterTaskId = after.Id
        });

        Assert.Equal(["A0", "A3", "A1", "A2"], await fixture.GetColumnTitlesAsync("A"));
        Assert.NotEmpty(result.AffectedTasks);
        await fixture.AssertStrictlyIncreasingPositionKeysAsync("A");
    }

    [Fact]
    public async Task MoveTaskAsync_RejectsNeighborsFromDifferentColumn()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var moved = await fixture.GetTaskByTitleAsync("A1");
        var wrongColumnNeighbor = await fixture.GetTaskByTitleAsync("B0");

        await Assert.ThrowsAsync<KanbanOperationException>(() =>
            subject.MoveTaskAsync(fixture.WorkspaceId, moved.Id, new MoveTaskRequestDto
            {
                Category = "A",
                BeforeTaskId = wrongColumnNeighbor.Id
            }));
    }

    [Fact]
    public async Task SaveTaskAsync_RejectsNewTaskWhenTaskLimitIsReached()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject(new LimitedTaskBillingFeatureGate(6));

        var exception = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            subject.SaveTaskAsync(new TaskDto
            {
                BoardId = fixture.BoardId,
                Title = "New task",
                Category = "A"
            }));

        Assert.Equal("max_tasks", exception.FeatureKey);
    }

    [Fact]
    public async Task SaveTaskAsync_IgnoresTasksUnderArchivedParentsWhenEnforcingLimit()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        await fixture.AddTasksUnderArchivedParentsAsync();
        var subject = fixture.CreateSubject(new LimitedTaskBillingFeatureGate(7));

        var created = await subject.SaveTaskAsync(new TaskDto
        {
            BoardId = fixture.BoardId,
            Title = "Allowed task",
            Category = "A"
        });

        Assert.True(created.Id > 0);
    }

    [Fact]
    public async Task SaveTaskAsync_RestoredParentsMakeDescendantTasksCountAgain()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        await fixture.AddTasksUnderArchivedParentsAsync();
        await fixture.RestoreArchivedParentsAsync();
        var subject = fixture.CreateSubject(new LimitedTaskBillingFeatureGate(7));

        var exception = await Assert.ThrowsAsync<BillingFeatureDeniedException>(() =>
            subject.SaveTaskAsync(new TaskDto
            {
                BoardId = fixture.BoardId,
                Title = "Blocked after restore",
                Category = "A"
            }));

        Assert.Equal("max_tasks", exception.FeatureKey);
        Assert.Equal(8, await fixture.GetTaskCountAsync());
    }

    [Fact]
    public async Task SaveTaskAsync_NormalizesTaskDateFieldsToUtc()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();

        await subject.SaveTaskAsync(new TaskDto
        {
            BoardId = fixture.BoardId,
            Title = "Offset task",
            Category = "A",
            StartAt = new DateTimeOffset(2026, 7, 8, 9, 0, 0, TimeSpan.FromHours(-4)),
            DueAt = new DateTimeOffset(2026, 7, 8, 10, 0, 0, TimeSpan.FromHours(-4)),
            EndAt = new DateTimeOffset(2026, 7, 8, 11, 0, 0, TimeSpan.FromHours(-4)),
            FinishedAt = new DateTimeOffset(2026, 7, 8, 12, 0, 0, TimeSpan.FromHours(-4)),
            IsArchived = true,
            ArchivedAt = new DateTimeOffset(2026, 7, 8, 13, 0, 0, TimeSpan.FromHours(-4))
        });

        var task = await fixture.GetTaskByTitleAsync("Offset task");

        Assert.Equal(TimeSpan.Zero, task.StartAt?.Offset);
        Assert.Equal(TimeSpan.Zero, task.DueAt?.Offset);
        Assert.Equal(TimeSpan.Zero, task.EndAt?.Offset);
        Assert.Equal(TimeSpan.Zero, task.FinishedAt?.Offset);
        Assert.Equal(TimeSpan.Zero, task.ArchivedAt?.Offset);
        Assert.Equal(new DateTimeOffset(2026, 7, 8, 13, 0, 0, TimeSpan.Zero), task.StartAt);
        Assert.Equal(new DateTimeOffset(2026, 7, 8, 14, 0, 0, TimeSpan.Zero), task.DueAt);
    }

    [Fact]
    public async Task SaveTaskAsync_PreservesArchiveTimeForLegacySaves_AndClearsItOnRestore()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var originalArchiveTime = new DateTimeOffset(2026, 7, 8, 17, 0, 0, TimeSpan.Zero);
        var task = await subject.SaveTaskAsync(new TaskDto
        {
            BoardId = fixture.BoardId, Title = "Archive timestamp", Category = "A",
            IsArchived = true, ArchivedAt = originalArchiveTime
        });
        task.ArchivedAt = null; // WinUI's presentation mapping does not send this field.
        var saved = await subject.SaveTaskAsync(task);
        Assert.Equal(originalArchiveTime, saved.ArchivedAt);
        task.IsArchived = false;
        task.ArchivedAt = originalArchiveTime; // Older React restoration retains it.
        var restored = await subject.SaveTaskAsync(task);
        Assert.Null(restored.ArchivedAt);
        Assert.False(restored.IsArchived);

        task.IsArchived = true;
        task.ArchivedAt = null;
        var before = DateTimeOffset.UtcNow;
        var archivedAgain = await subject.SaveTaskAsync(task);
        Assert.InRange(archivedAgain.ArchivedAt!.Value, before, DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task DeleteColumnAsync_RejectsNonDestructiveDeleteWhenTasksRemain()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var column = Assert.Single(
            await subject.GetColumnsAsync(fixture.WorkspaceId, fixture.BoardId),
            item => item.ColumnName == "A");

        var exception = await Assert.ThrowsAsync<KanbanOperationException>(() =>
            subject.DeleteColumnAsync(
                fixture.WorkspaceId,
                fixture.BoardId,
                column.Id,
                deleteTasks: false));

        Assert.Equal(KanbanOperationException.ColumnNotEmpty, exception.Code);
        Assert.Contains(await subject.GetColumnsAsync(fixture.WorkspaceId, fixture.BoardId), item => item.Id == column.Id);
        Assert.Equal(4, await fixture.GetTaskCountInColumnAsync(fixture.BoardId, "A"));
    }

    [Fact]
    public async Task DeleteColumnAsync_ExplicitTaskDeletionCannotLeaveOrphanedCategories()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var column = Assert.Single(
            await subject.GetColumnsAsync(fixture.WorkspaceId, fixture.BoardId),
            item => item.ColumnName == "A");

        await subject.DeleteColumnAsync(
            fixture.WorkspaceId,
            fixture.BoardId,
            column.Id,
            deleteTasks: true);

        Assert.DoesNotContain(
            await subject.GetColumnsAsync(fixture.WorkspaceId, fixture.BoardId),
            item => item.ColumnName == "A");
        Assert.Equal(0, await fixture.GetTaskCountInColumnAsync(fixture.BoardId, "A"));
    }

    [Fact]
    public async Task SaveTaskAsync_MovesExistingTaskToValidatedDestinationBoardAndAppendsOrder()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var destinationBoardId = await fixture.AddDestinationBoardAsync();
        var subject = fixture.CreateSubject();
        var task = await subject.GetTaskAsync(fixture.WorkspaceId, (await fixture.GetTaskByTitleAsync("A1")).Id);
        Assert.NotNull(task);
        task!.BoardId = destinationBoardId;
        task.Category = "Done";

        var saved = await subject.SaveTaskAsync(fixture.WorkspaceId, task);

        Assert.Equal(destinationBoardId, saved.BoardId);
        Assert.Equal(destinationBoardId, saved.Board?.Id);
        Assert.Equal(fixture.WorkspaceId, saved.Board?.WorkspaceId);
        Assert.Equal(["Destination task", "A1"], await fixture.GetBoardColumnTitlesAsync(destinationBoardId, "Done"));
        Assert.DoesNotContain("A1", await fixture.GetBoardColumnTitlesAsync(fixture.BoardId, "A"));
    }

    [Fact]
    public async Task SaveTaskAsync_RejectsMissingDestinationColumnWithoutMovingTask()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var destinationBoardId = await fixture.AddDestinationBoardAsync();
        var subject = fixture.CreateSubject();
        var task = await subject.GetTaskAsync(fixture.WorkspaceId, (await fixture.GetTaskByTitleAsync("A1")).Id);
        Assert.NotNull(task);
        task!.BoardId = destinationBoardId;
        task.Category = "Missing";

        var exception = await Assert.ThrowsAsync<KanbanOperationException>(() =>
            subject.SaveTaskAsync(fixture.WorkspaceId, task));

        Assert.Equal(KanbanOperationException.TaskColumnNotFound, exception.Code);
        Assert.Contains("A1", await fixture.GetBoardColumnTitlesAsync(fixture.BoardId, "A"));
        Assert.DoesNotContain("A1", await fixture.GetBoardColumnTitlesAsync(destinationBoardId, "Done"));
    }

    [Fact]
    public async Task SaveTaskAsync_RejectsMissingDestinationBoardWithoutMovingTask()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var task = await subject.GetTaskAsync(fixture.WorkspaceId, (await fixture.GetTaskByTitleAsync("A1")).Id);
        Assert.NotNull(task);
        task!.BoardId = int.MaxValue;
        task.Category = "Done";

        var exception = await Assert.ThrowsAsync<KanbanOperationException>(() =>
            subject.SaveTaskAsync(fixture.WorkspaceId, task));

        Assert.Equal(KanbanOperationException.TaskBoardNotFound, exception.Code);
        Assert.Contains("A1", await fixture.GetBoardColumnTitlesAsync(fixture.BoardId, "A"));
    }

    [Fact]
    public async Task ReorderStepsAsync_RequiresExactStepSetAndPersistsCompleteOrderAtomically()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var task = await fixture.GetTaskByTitleAsync("A1");
        var first = await subject.SaveStepAsync(fixture.WorkspaceId, new TaskStepDto { TaskId = task.Id, Title = "First", Position = 0 });
        var second = await subject.SaveStepAsync(fixture.WorkspaceId, new TaskStepDto { TaskId = task.Id, Title = "Second", Position = 1 });
        var third = await subject.SaveStepAsync(fixture.WorkspaceId, new TaskStepDto { TaskId = task.Id, Title = "Third", Position = 2 });

        await subject.ReorderStepsAsync(fixture.WorkspaceId, task.Id, [third.Id, first.Id, second.Id]);

        Assert.Equal(["Third", "First", "Second"], await fixture.GetStepTitlesAsync(task.Id));

        var exception = await Assert.ThrowsAsync<KanbanOperationException>(() =>
            subject.ReorderStepsAsync(fixture.WorkspaceId, task.Id, [third.Id, third.Id, first.Id]));

        Assert.Equal(KanbanOperationException.TaskStepOrderInvalid, exception.Code);
        Assert.Equal(["Third", "First", "Second"], await fixture.GetStepTitlesAsync(task.Id));

        exception = await Assert.ThrowsAsync<KanbanOperationException>(() =>
            subject.ReorderStepsAsync(fixture.WorkspaceId, task.Id, [third.Id, first.Id, int.MaxValue]));

        Assert.Equal(KanbanOperationException.TaskStepOrderInvalid, exception.Code);
        Assert.Equal(["Third", "First", "Second"], await fixture.GetStepTitlesAsync(task.Id));
    }

    [Fact]
    public async Task GetActivityAsync_FreshTaskReturnsEmptyList()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var task = await fixture.GetTaskByTitleAsync("A1");

        var activity = await subject.GetActivityAsync(fixture.WorkspaceId, task.Id);

        Assert.Empty(activity);
    }

    [Fact]
    public async Task AddSystemActivityAsync_CreatesKoraAuthoredEntry()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var task = await fixture.GetTaskByTitleAsync("A1");

        var entry = await subject.AddSystemActivityAsync(
            fixture.WorkspaceId,
            task.Id,
            new CreateTaskActivityEntryRequestDto { Body = "Posted from Kora." },
            "Kora (AI)");

        Assert.Equal("Kora (AI)", entry.AuthorDisplayName);
        Assert.Null(entry.AuthorUserProfileId);
        Assert.Equal("Posted from Kora.", entry.Body);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AddSystemActivityAsync_RejectsEmptyBody(string body)
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var task = await fixture.GetTaskByTitleAsync("A1");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            subject.AddSystemActivityAsync(
                fixture.WorkspaceId,
                task.Id,
                new CreateTaskActivityEntryRequestDto { Body = body },
                "Kora (AI)"));
    }

    [Fact]
    public async Task AddSystemActivityAsync_RejectsOverlongBody()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var task = await fixture.GetTaskByTitleAsync("A1");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            subject.AddSystemActivityAsync(
                fixture.WorkspaceId,
                task.Id,
                new CreateTaskActivityEntryRequestDto { Body = new string('x', 4001) },
                "Kora (AI)"));
    }

    [Fact]
    public async Task AddSystemActivityAsync_RejectsMissingTask()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            subject.AddSystemActivityAsync(
                fixture.WorkspaceId,
                999_999,
                new CreateTaskActivityEntryRequestDto { Body = "Not allowed." },
                "Kora (AI)"));
    }

    [Fact]
    public async Task KanbanAiToolExecutor_SearchReturnsUsefulScopedTaskText()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var executor = fixture.CreateAiExecutor();
        var task = await fixture.GetTaskByTitleAsync("A1");
        using var args = JsonDocument.Parse($$"""
            { "workspaceId": {{fixture.WorkspaceId}}, "query": "A1" }
            """);

        var result = await executor.ExecuteAsync(new AiToolCall("search_tasks", args.RootElement.Clone()));

        Assert.True(result.Success);
        Assert.StartsWith("Found 1 task.", result.Content);
        Assert.Contains($"[A1](/boards?workspaceId={fixture.WorkspaceId}&taskId={task.Id}&boardId={task.BoardId})", result.Content);
        Assert.DoesNotContain("A2", result.Content);
        Assert.NotNull(result.Data);
    }

    [Fact]
    public async Task KanbanAiToolExecutor_PostTaskActivityUpdateCreatesKoraEntry()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var executor = fixture.CreateAiExecutor(subject);
        var task = await fixture.GetTaskByTitleAsync("A1");
        using var args = JsonDocument.Parse($$"""
            {
              "workspaceId": {{fixture.WorkspaceId}},
              "taskId": {{task.Id}},
              "body": "Kora says this is ready for review."
            }
            """);

        var result = await executor.ExecuteAsync(new AiToolCall("post_task_activity_update", args.RootElement.Clone()));

        Assert.True(result.Success);
        var activity = await subject.GetActivityAsync(fixture.WorkspaceId, task.Id);
        var entry = Assert.Single(activity);
        Assert.Equal("Kora (AI)", entry.AuthorDisplayName);
        Assert.Equal("Kora says this is ready for review.", entry.Body);
    }

    [Fact]
    public async Task KanbanAiToolExecutor_DeleteTaskActivityUpdateHidesEntry()
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var executor = fixture.CreateAiExecutor(subject);
        var task = await fixture.GetTaskByTitleAsync("A1");
        var entry = await subject.AddSystemActivityAsync(
            fixture.WorkspaceId,
            task.Id,
            new CreateTaskActivityEntryRequestDto { Body = "Remove this update." },
            "Kora (AI)");
        using var args = JsonDocument.Parse($$"""
            {
              "workspaceId": {{fixture.WorkspaceId}},
              "taskId": {{task.Id}},
              "activityId": {{entry.Id}}
            }
            """);

        var result = await executor.ExecuteAsync(new AiToolCall("delete_task_activity_update", args.RootElement.Clone()));

        Assert.True(result.Success);
        Assert.Empty(await subject.GetActivityAsync(fixture.WorkspaceId, task.Id));
    }

    private sealed class KanbanMoveFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly TestDbContextFactory _factory;
        private readonly FakeWorkspaceProvisioningService _workspaces;

        private KanbanMoveFixture(
            SqliteConnection connection,
            TestDbContextFactory factory,
            FakeWorkspaceProvisioningService workspaces,
            int workspaceId,
            int boardId)
        {
            _connection = connection;
            _factory = factory;
            _workspaces = workspaces;
            WorkspaceId = workspaceId;
            BoardId = boardId;
        }

        public int WorkspaceId { get; }

        public int BoardId { get; }

        public async Task<int> GetTotalTaskCountAsync()
        {
            await using var db = await _factory.CreateDbContextAsync();
            return await db.Tasks.CountAsync();
        }

        public async Task<DateTimeOffset?> GetBoardArchiveDateAsync(int boardId)
        {
            await using var db = await _factory.CreateDbContextAsync();
            return (await db.Boards.SingleAsync(board => board.Id == boardId)).ArchivedAt;
        }

        public WorkspaceKanbanService CreateSubject(IBillingFeatureGate? billingFeatureGate = null) => new(
            _factory,
            _workspaces,
            billingFeatureGate ?? new AllowAllBillingFeatureGate(),
            new NoOpTaskReminderJobService(),
            NullLogger<WorkspaceKanbanService>.Instance);

        public KanbanAiToolExecutor CreateAiExecutor(WorkspaceKanbanService? subject = null) => new(
            subject ?? CreateSubject(), new AiToolReadService(
                new PagedCollectionService(new EfPagedCollectionRepository(_factory), new TestAiCursorCodec()), _workspaces));

        public async Task SeedAiReadCollectionsAsync(int taskCount, int boardCount)
        {
            await using var db = await _factory.CreateDbContextAsync();
            db.Tasks.AddRange(Enumerable.Range(0, taskCount).Select(index => new TaskEntity
            {
                BoardId = BoardId, Title = $"AI search fixture {index:D4}",
                Description = new string('x', 4000), Category = "A", PositionKey = index + 1
            }));
            db.Boards.AddRange(Enumerable.Range(0, boardCount).Select(index => new BoardEntity
            {
                WorkspaceId = WorkspaceId, Name = $"AI board fixture {index:D4}"
            }));
            await db.SaveChangesAsync();
        }

        public static async Task<KanbanMoveFixture> CreateAsync(bool tightPositions = false,
            DbCommandInterceptor? commandInterceptor = null)
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();
            var optionsBuilder = new DbContextOptionsBuilder<KanbanDbContext>().UseSqlite(connection);
            if (commandInterceptor is not null)
                optionsBuilder.AddInterceptors(commandInterceptor);
            var options = optionsBuilder.Options;
            var factory = new TestDbContextFactory(options);
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.EnsureCreatedAsync();

            var workspace = new WorkspaceEntity { Name = "Move Tests", Slug = "move-tests" };
            var user = new UserProfileEntity
            {
                Provider = "MicrosoftEntra",
                SubjectId = "move-test-user",
                DisplayName = "Move Test User",
                Email = "move-test@example.com"
            };
            var board = new BoardEntity { Name = "Move Board", Workspace = workspace };
            db.UserProfiles.Add(user);
            db.Workspaces.Add(workspace);
            db.Boards.Add(board);
            await db.SaveChangesAsync();

            db.WorkspaceMembers.Add(new WorkspaceMemberEntity
            {
                WorkspaceId = workspace.Id,
                UserProfileId = user.Id,
                Role = "Owner"
            });
            // EnsureCreated does not install the production revision triggers.
            db.CollectionRevisions.Add(new CollectionRevisionEntity { Scope = $"workspace:{workspace.Id}", Revision = 1 });
            db.Columns.AddRange(
                new ColumnEntity { BoardId = board.Id, ColumnName = "A", Position = 0 },
                new ColumnEntity { BoardId = board.Id, ColumnName = "B", Position = 1 });
            db.Tasks.AddRange(
                CreateTask(board.Id, "A0", "A", tightPositions ? 10 : TaskOrdering.PositionKeyStep),
                CreateTask(board.Id, "A1", "A", tightPositions ? 11 : TaskOrdering.PositionKeyStep * 2),
                CreateTask(board.Id, "A2", "A", tightPositions ? 12 : TaskOrdering.PositionKeyStep * 3),
                CreateTask(board.Id, "A3", "A", tightPositions ? 13 : TaskOrdering.PositionKeyStep * 4),
                CreateTask(board.Id, "B0", "B", TaskOrdering.PositionKeyStep),
                CreateTask(board.Id, "B1", "B", TaskOrdering.PositionKeyStep * 2));
            await db.SaveChangesAsync();

            var workspaces = new FakeWorkspaceProvisioningService(new WorkspaceDto
            {
                Id = workspace.Id,
                Name = workspace.Name,
                Slug = workspace.Slug
            });
            return new KanbanMoveFixture(connection, factory, workspaces, workspace.Id, board.Id);
        }

        public async Task<TaskEntity> GetTaskByTitleAsync(string title)
        {
            await using var db = await _factory.CreateDbContextAsync();
            return await db.Tasks.SingleAsync(task => task.Title == title);
        }

        public async Task AddTasksUnderArchivedParentsAsync()
        {
            await using var db = await _factory.CreateDbContextAsync();
            var archivedWorkspace = new WorkspaceEntity
            {
                Name = "Archived workspace",
                Slug = "archived-workspace",
                ArchivedAt = DateTimeOffset.UtcNow
            };
            var archivedBoard = new BoardEntity
            {
                WorkspaceId = WorkspaceId,
                Name = "Archived board",
                ArchivedAt = DateTimeOffset.UtcNow
            };
            var boardInArchivedWorkspace = new BoardEntity
            {
                Workspace = archivedWorkspace,
                Name = "Hidden board"
            };
            db.AddRange(archivedWorkspace, archivedBoard, boardInArchivedWorkspace);
            await db.SaveChangesAsync();

            db.WorkspaceMembers.Add(new WorkspaceMemberEntity
            {
                WorkspaceId = archivedWorkspace.Id,
                UserProfileId = 1,
                Role = "Owner"
            });
            db.Tasks.AddRange(
                CreateTask(archivedBoard.Id, "Task under archived board", "A", TaskOrdering.PositionKeyStep),
                CreateTask(boardInArchivedWorkspace.Id, "Task under archived workspace", "A", TaskOrdering.PositionKeyStep));
            await db.SaveChangesAsync();
        }

        public async Task SetTaskUpdatedAtAsync(int taskId, DateTimeOffset timestamp)
        {
            await using var db = await _factory.CreateDbContextAsync();
            var task = await db.Tasks.SingleAsync(item => item.Id == taskId);
            task.UpdatedAt = timestamp;
            await db.SaveChangesAsync();
        }

        public async Task RestoreArchivedParentsAsync()
        {
            await using var db = await _factory.CreateDbContextAsync();
            var archivedWorkspace = await db.Workspaces.SingleAsync(workspace => workspace.Slug == "archived-workspace");
            var archivedBoard = await db.Boards.SingleAsync(board => board.Name == "Archived board");
            archivedWorkspace.ArchivedAt = null;
            archivedBoard.ArchivedAt = null;
            await db.SaveChangesAsync();
        }

        public async Task<int> GetTaskCountAsync()
        {
            await using var db = await _factory.CreateDbContextAsync();
            return await db.Tasks.CountAsync();
        }

        public async Task<int> GetTaskCountInColumnAsync(int boardId, string category)
        {
            await using var db = await _factory.CreateDbContextAsync();
            return await db.Tasks.CountAsync(task => task.BoardId == boardId && task.Category == category);
        }

        public async Task<int> AddDestinationBoardAsync()
        {
            await using var db = await _factory.CreateDbContextAsync();
            var board = new BoardEntity
            {
                WorkspaceId = WorkspaceId,
                Name = "Destination board"
            };
            db.Boards.Add(board);
            await db.SaveChangesAsync();
            db.Columns.Add(new ColumnEntity
            {
                BoardId = board.Id,
                ColumnName = "Done",
                Position = 0
            });
            db.Tasks.Add(CreateTask(
                board.Id,
                "Destination task",
                "Done",
                TaskOrdering.PositionKeyStep));
            await db.SaveChangesAsync();
            return board.Id;
        }

        public async Task<int> GetBoardCountAsync()
        {
            await using var db = await _factory.CreateDbContextAsync();
            return await db.Boards.CountAsync();
        }

        public async Task AddTaskAndListItemTagsAsync()
        {
            await using var db = await _factory.CreateDbContextAsync();
            var task = await db.Tasks.SingleAsync(item => item.Title == "A0");
            task.Tags = "shared,TaskOnly";
            var list = new TaskListEntity
            {
                WorkspaceId = WorkspaceId,
                Name = "Tag list",
                NormalizedName = "TAG LIST"
            };
            db.Lists.Add(list);
            db.ListItems.Add(new TaskListItemEntity
            {
                List = list,
                Title = "Tagged item",
                Tags = "SHARED,ListOnly"
            });
            await db.SaveChangesAsync();
        }

        public async Task<string> GetTaskTagsAsync(string title)
        {
            await using var db = await _factory.CreateDbContextAsync();
            return await db.Tasks.Where(task => task.Title == title).Select(task => task.Tags).SingleAsync();
        }

        public async Task<string> GetListItemTagsAsync()
        {
            await using var db = await _factory.CreateDbContextAsync();
            return await db.ListItems.Where(item => item.Title == "Tagged item").Select(item => item.Tags).SingleAsync();
        }

        public async Task<IReadOnlyList<string>> GetColumnTitlesAsync(string category)
        {
            await using var db = await _factory.CreateDbContextAsync();
            return await db.Tasks
                .Where(task => task.Category == category && !task.IsArchived)
                .OrderBy(task => task.PositionKey)
                .ThenBy(task => task.Id)
                .Select(task => task.Title)
                .ToListAsync();
        }

        public async Task<IReadOnlyList<string>> GetBoardColumnTitlesAsync(int boardId, string category)
        {
            await using var db = await _factory.CreateDbContextAsync();
            return await db.Tasks
                .Where(task => task.BoardId == boardId && task.Category == category && !task.IsArchived)
                .OrderBy(task => task.PositionKey)
                .ThenBy(task => task.Id)
                .Select(task => task.Title)
                .ToListAsync();
        }

        public async Task<int> SeedStepsAsync(int taskId, int count)
        {
            await using var db = await _factory.CreateDbContextAsync();
            var steps = Enumerable.Range(0, count).Select(position => new TaskStepEntity
            {
                TaskId = taskId, Title = $"Checklist entry {position}", Position = position
            }).ToArray();
            db.Steps.AddRange(steps);
            await db.SaveChangesAsync();
            return steps[count / 2].Id;
        }

        public async Task<(int TaskId, int StepId)> SeedStepInAnotherWorkspaceAsync()
        {
            await using var db = await _factory.CreateDbContextAsync();
            var workspace = new WorkspaceEntity { Name = "Other workspace", Slug = "other-checklist-workspace" };
            var board = new BoardEntity { Workspace = workspace, Name = "Other board" };
            var task = new TaskEntity { Board = board, Title = "Other task", Category = "Open" };
            var step = new TaskStepEntity { Task = task, Title = "Private checklist entry" };
            db.Steps.Add(step);
            await db.SaveChangesAsync();
            return (task.Id, step.Id);
        }

        public async Task<IReadOnlyList<string>> GetStepTitlesAsync(int taskId)
        {
            await using var db = await _factory.CreateDbContextAsync();
            return await db.Steps
                .Where(step => step.TaskId == taskId)
                .OrderBy(step => step.Position)
                .ThenBy(step => step.Id)
                .Select(step => step.Title)
                .ToListAsync();
        }

        public async Task AssertStrictlyIncreasingPositionKeysAsync(string category)
        {
            await using var db = await _factory.CreateDbContextAsync();
            var keys = await db.Tasks
                .Where(task => task.Category == category && !task.IsArchived)
                .OrderBy(task => task.PositionKey)
                .ThenBy(task => task.Id)
                .Select(task => task.PositionKey)
                .ToListAsync();
            Assert.Equal(keys.OrderBy(key => key), keys);
            Assert.Equal(keys.Count, keys.Distinct().Count());
        }

        public ValueTask DisposeAsync() => _connection.DisposeAsync();

        private static TaskEntity CreateTask(int boardId, string title, string category, long positionKey) =>
            new()
            {
                BoardId = boardId,
                Title = title,
                Category = category,
                PositionKey = positionKey
            };
    }

    private sealed class TestDbContextFactory(DbContextOptions<KanbanDbContext> options) : IDbContextFactory<KanbanDbContext>
    {
        public KanbanDbContext CreateDbContext() => new(options);

        public ValueTask<KanbanDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromResult(CreateDbContext());
    }

    private sealed class TestAiCursorCodec : IPageCursorCodec
    {
        public string Protect(PageCursorState state) => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(state));
        public PageCursorState Unprotect(string cursor) =>
            JsonSerializer.Deserialize<PageCursorState>(Convert.FromBase64String(cursor))!;
    }

    private sealed class FakeWorkspaceProvisioningService(params WorkspaceDto[] workspaces) : IWorkspaceProvisioningService
    {
        public Task ArchiveWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<WorkspaceDto> CreateWorkspaceAsync(WorkspaceDto workspace, CancellationToken cancellationToken = default) => Task.FromResult(workspace);

        public Task<WorkspaceSession> GetOrCreateDefaultWorkspaceAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new WorkspaceSession(1, workspaces[0].Id, workspaces[0].Name));

        public Task<WorkspaceSession> GetDefaultWorkspaceAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new WorkspaceSession(1, workspaces[0].Id, workspaces[0].Name));

        public Task<int> GetOrProvisionUserProfileIdAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(1);

        public Task<WorkspaceSession> GetWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default)
        {
            var workspace = workspaces.First(item => item.Id == workspaceId);
            return Task.FromResult(new WorkspaceSession(1, workspace.Id, workspace.Name));
        }

        public Task<WorkspaceDto> GetWorkspaceDetailsAsync(int workspaceId, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<WorkspaceDto>>(workspaces);

        public Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(bool includeArchived, CancellationToken cancellationToken = default)
            => GetWorkspacesAsync(cancellationToken);

        public Task<WorkspaceDto> RestoreWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default)
            => Task.FromResult(workspaces.First(item => item.Id == workspaceId));

        public Task<WorkspaceDto> UpdateWorkspaceAsync(int workspaceId, UpdateWorkspaceRequestDto workspace, CancellationToken cancellationToken = default) => Task.FromResult(new WorkspaceDto
        {
            Id = workspaceId,
            Name = workspace.Name,
            Description = workspace.Description ?? string.Empty
        });
    }

    private sealed class AllowAllBillingFeatureGate : IBillingFeatureGate
    {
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

    private sealed class RecordingBoardBillingFeatureGate : IBillingFeatureGate
    {
        public int BoardCreationChecks { get; private set; }

        public Task EnsureBoardCreationAllowedAsync(string accountId, int currentBoardCount, CancellationToken cancellationToken = default)
        {
            BoardCreationChecks++;
            return Task.CompletedTask;
        }

        public Task EnsureAiAssistantAllowedAsync(string accountId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureWorkspaceCreationAllowedAsync(string accountId, int currentWorkspaceCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<WorkspaceCreationPolicy> GetWorkspaceCreationPolicyAsync(string accountId, CancellationToken cancellationToken = default) =>
            Task.FromResult(WorkspaceCreationPolicy.Unlimited);
        public Task EnsureTaskCreationAllowedAsync(string accountId, int currentTaskCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureListCreationAllowedAsync(string accountId, int currentListCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureListItemCreationAllowedAsync(string accountId, int currentListItemCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureWorkspaceAccessAllowedAsync(string accountId, CancellationToken cancellationToken = default, bool forceRefresh = false) => Task.CompletedTask;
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

    private sealed class LimitedTaskBillingFeatureGate(long maxTasks, long? maxBoards = null) : IBillingFeatureGate
    {
        public Task EnsureAiAssistantAllowedAsync(string accountId, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task EnsureWorkspaceCreationAllowedAsync(string accountId, int currentWorkspaceCount, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<WorkspaceCreationPolicy> GetWorkspaceCreationPolicyAsync(string accountId, CancellationToken cancellationToken = default) =>
            Task.FromResult(WorkspaceCreationPolicy.Unlimited);

        public Task EnsureBoardCreationAllowedAsync(string accountId, int currentBoardCount, CancellationToken cancellationToken = default)
        {
            if (maxBoards is { } limit && currentBoardCount >= limit)
                throw new BillingFeatureDeniedException("max_boards", "Board limit reached.");
            return Task.CompletedTask;
        }

        public Task EnsureTaskCreationAllowedAsync(string accountId, int currentTaskCount, CancellationToken cancellationToken = default)
        {
            if (currentTaskCount >= maxTasks)
            {
                throw new BillingFeatureDeniedException("max_tasks", $"Your current plan allows up to {maxTasks:N0} tasks.");
            }

            return Task.CompletedTask;
        }

        public Task EnsureListCreationAllowedAsync(string accountId, int currentListCount, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task EnsureListItemCreationAllowedAsync(string accountId, int currentListItemCount, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task EnsureWorkspaceAccessAllowedAsync(string accountId, CancellationToken cancellationToken = default, bool forceRefresh = false) => Task.CompletedTask;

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

    private sealed class NoOpTaskReminderJobService : ITaskReminderJobService
    {
        public Task RecalculateForTaskAsync(
            KanbanDbContext db,
            TaskEntity task,
            int userProfileId,
            int workspaceId,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task CancelForTaskAsync(KanbanDbContext db, int taskId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<int> SuspendForWorkspaceAsync(KanbanDbContext db, int workspaceId, CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task ResumeForWorkspaceAsync(KanbanDbContext db, int workspaceId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
