using KanbanTasker.Application.Agenda;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Xunit;

namespace KanbanTasker.Application.Tests.Agenda;

public sealed class AgendaServiceTests
{
    [Fact]
    public async Task Today_CurrentScope_ReturnsOnlySelectedWorkspace()
    {
        await using var fixture = await AgendaFixture.CreateAsync();
        var subject = fixture.CreateSubject();

        var agenda = await subject.GetTodayAsync(new AgendaQuery
        {
            Scope = AgendaScope.Current,
            WorkspaceId = fixture.WorkspaceOneId,
            Date = fixture.Today
        });

        Assert.Single(agenda.DueToday);
        Assert.Equal("Workspace one task", agenda.DueToday[0].Title);
        Assert.Single(agenda.ListItemsDueToday);
        Assert.Equal("Workspace one item", agenda.ListItemsDueToday[0].Title);
    }

    [Fact]
    public async Task Today_AllScope_ReturnsAllActiveWorkspaces()
    {
        await using var fixture = await AgendaFixture.CreateAsync();
        var subject = fixture.CreateSubject();

        var agenda = await subject.GetTodayAsync(new AgendaQuery
        {
            Scope = AgendaScope.All,
            Date = fixture.Today
        });

        Assert.Equal(["Workspace one task", "Workspace two task"], agenda.DueToday.Select(task => task.Title).Order());
        Assert.Equal(["Workspace one item", "Workspace two item"], agenda.ListItemsDueToday.Select(item => item.Title).Order());
    }

    [Fact]
    public async Task Today_HighPriorityIncludesCriticalAheadOfHigh()
    {
        await using var fixture = await AgendaFixture.CreateAsync();
        await fixture.AddTaskAsync("Critical attention", "Critical");
        var subject = fixture.CreateSubject();

        var agenda = await subject.GetTodayAsync(new AgendaQuery
        {
            Scope = AgendaScope.Current,
            WorkspaceId = fixture.WorkspaceOneId,
            Date = fixture.Today
        });

        Assert.Equal(
            ["Critical attention", "Workspace one task"],
            agenda.HighPriority.Select(task => task.Title));
    }

    [Fact]
    public async Task MyPlate_SortsCriticalAheadOfHighAndKnownPriorities()
    {
        await using var fixture = await AgendaFixture.CreateAsync();
        await fixture.AddTaskAsync("Critical attention", "Critical");
        var subject = fixture.CreateSubject();

        var agenda = await subject.GetMyPlateAsync(new AgendaQuery
        {
            Scope = AgendaScope.Current,
            WorkspaceId = fixture.WorkspaceOneId
        });

        Assert.Equal("Critical attention", agenda.Tasks[0].Title);
        Assert.Equal("Workspace one task", agenda.Tasks[1].Title);
    }

    [Fact]
    public async Task Schedule_AllMode_DeduplicatesWorkBlockTaskOccurrences()
    {
        await using var fixture = await AgendaFixture.CreateAsync();
        var subject = fixture.CreateSubject();

        var schedule = await subject.GetScheduleAsync(new AgendaQuery
        {
            Scope = AgendaScope.Current,
            WorkspaceId = fixture.WorkspaceOneId,
            From = fixture.Today,
            To = fixture.Today.AddDays(1),
            DisplayMode = ScheduleDisplayMode.All
        });

        Assert.Contains(schedule.Occurrences, occurrence => occurrence.Title == "Workspace one task" && occurrence.Kind == ScheduleOccurrenceKind.Due);
        var workBlockOccurrences = schedule.Occurrences.Where(occurrence => occurrence.Title == "Workspace one work block").ToList();
        var occurrence = Assert.Single(workBlockOccurrences);
        Assert.Equal(ScheduleOccurrenceKind.WorkBlock, occurrence.Kind);
        Assert.Equal(fixture.Today.AddHours(10), occurrence.TaskStartAt);
        Assert.Equal(fixture.Today.AddHours(11), occurrence.TaskEndAt);
    }

    [Fact]
    public void Schedule_AllMode_ReturnsSeparateDueMarkerWhenDueIsOutsideWorkBlock()
    {
        var start = new DateTimeOffset(2026, 5, 18, 10, 0, 0, TimeSpan.Zero);
        var schedule = ScheduleOccurrenceBuilder.Build(
            [
                new AgendaTaskDto
                {
                    Id = 10,
                    BoardId = 1,
                    WorkspaceId = 1,
                    WorkspaceName = "Workspace",
                    BoardName = "Board",
                    Title = "Work then due later",
                    Category = "Open",
                    ColumnName = "Open",
                    StartAt = start,
                    EndAt = start.AddHours(1),
                    DueAt = start.AddHours(4),
                    ColorKey = "Medium"
                }
            ],
            new AgendaQuery
            {
                Scope = AgendaScope.Current,
                WorkspaceId = 1,
                From = StartOfDay(start),
                To = StartOfDay(start).AddDays(1),
                DisplayMode = ScheduleDisplayMode.All
            });

        Assert.Collection(
            schedule.Occurrences.OrderBy(item => item.StartsAt),
            work => Assert.Equal(ScheduleOccurrenceKind.WorkBlock, work.Kind),
            due => Assert.Equal(ScheduleOccurrenceKind.Due, due.Kind));
    }

    [Fact]
    public void Schedule_AllMode_RendersStartOnlyTaskAsStart()
    {
        var start = new DateTimeOffset(2026, 5, 18, 6, 0, 0, TimeSpan.Zero);
        var schedule = ScheduleOccurrenceBuilder.Build(
            [
                new AgendaTaskDto
                {
                    Id = 11,
                    BoardId = 1,
                    WorkspaceId = 1,
                    WorkspaceName = "Workspace",
                    BoardName = "Board",
                    Title = "Start only",
                    Category = "Open",
                    ColumnName = "Open",
                    StartAt = start,
                    ColorKey = "Low"
                }
            ],
            new AgendaQuery
            {
                Scope = AgendaScope.Current,
                WorkspaceId = 1,
                From = StartOfDay(start),
                To = StartOfDay(start).AddDays(1),
                DisplayMode = ScheduleDisplayMode.All
            });

        var occurrence = Assert.Single(schedule.Occurrences);
        Assert.Equal(ScheduleOccurrenceKind.Start, occurrence.Kind);
        Assert.Equal(start, occurrence.StartsAt);
        Assert.Null(occurrence.TaskDueAt);
    }

    [Fact]
    public void Schedule_AllMode_SuppressesDueMarkerInsideWorkBlock()
    {
        var start = new DateTimeOffset(2026, 5, 18, 5, 30, 0, TimeSpan.Zero);
        var schedule = ScheduleOccurrenceBuilder.Build(
            [
                new AgendaTaskDto
                {
                    Id = 12,
                    BoardId = 1,
                    WorkspaceId = 1,
                    WorkspaceName = "Workspace",
                    BoardName = "Board",
                    Title = "Work block due at end",
                    Category = "Open",
                    ColumnName = "Open",
                    StartAt = start,
                    EndAt = start.AddHours(2),
                    DueAt = start.AddHours(2),
                    ColorKey = "Medium"
                }
            ],
            new AgendaQuery
            {
                Scope = AgendaScope.Current,
                WorkspaceId = 1,
                From = StartOfDay(start),
                To = StartOfDay(start).AddDays(1),
                DisplayMode = ScheduleDisplayMode.All
            });

        var occurrence = Assert.Single(schedule.Occurrences);
        Assert.Equal(ScheduleOccurrenceKind.WorkBlock, occurrence.Kind);
    }

    [Fact]
    public void Schedule_AllMode_RendersMultiDayWorkAsSingleRangeWithoutDueMarkers()
    {
        var start = new DateTimeOffset(2026, 5, 18, 20, 0, 0, TimeSpan.Zero);
        var end = start.AddDays(1).AddHours(1);
        var schedule = ScheduleOccurrenceBuilder.Build(
            [
                new AgendaTaskDto
                {
                    Id = 13,
                    BoardId = 1,
                    WorkspaceId = 1,
                    WorkspaceName = "Workspace",
                    BoardName = "Board",
                    Title = "Multi-day work",
                    Category = "Open",
                    ColumnName = "Open",
                    StartAt = start,
                    EndAt = end,
                    DueAt = end,
                    ColorKey = "Medium"
                }
            ],
            new AgendaQuery
            {
                Scope = AgendaScope.Current,
                WorkspaceId = 1,
                From = StartOfDay(start),
                To = StartOfDay(end).AddDays(1),
                DisplayMode = ScheduleDisplayMode.All
            });

        var occurrence = Assert.Single(schedule.Occurrences);
        Assert.Equal(ScheduleOccurrenceKind.WorkBlock, occurrence.Kind);
        Assert.False(occurrence.IsAllDay);
        Assert.Equal(start, occurrence.StartsAt);
        Assert.Equal(end, occurrence.EndsAt);
        Assert.Equal(start, occurrence.TaskStartAt);
        Assert.Equal(end, occurrence.TaskEndAt);
    }

    [Fact]
    public void Schedule_AllMode_DoesNotRenderNonRecurringMultiDayWorkInLaterWeek()
    {
        var start = new DateTimeOffset(2026, 7, 25, 8, 0, 0, TimeSpan.Zero);
        var end = new DateTimeOffset(2026, 7, 26, 9, 0, 0, TimeSpan.Zero);
        var schedule = ScheduleOccurrenceBuilder.Build(
            [
                new AgendaTaskDto
                {
                    Id = 35,
                    BoardId = 1,
                    WorkspaceId = 1,
                    WorkspaceName = "Workspace",
                    BoardName = "Board",
                    Title = "035 Triage customer note",
                    Category = "Closed",
                    ColumnName = "Closed",
                    StartAt = start,
                    EndAt = end,
                    DueAt = end,
                    RecurrenceKind = "None",
                    RecurrenceInterval = 1,
                    ColorKey = "None"
                }
            ],
            new AgendaQuery
            {
                Scope = AgendaScope.Current,
                WorkspaceId = 1,
                From = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero),
                To = new DateTimeOffset(2026, 8, 2, 0, 0, 0, TimeSpan.Zero),
                DisplayMode = ScheduleDisplayMode.All
            });

        Assert.Empty(schedule.Occurrences);
    }

    [Fact]
    public void Schedule_AllMode_RendersExplicitWeeklyMultiDayWorkInstance()
    {
        var start = new DateTimeOffset(2026, 7, 25, 8, 0, 0, TimeSpan.Zero);
        var end = new DateTimeOffset(2026, 7, 26, 9, 0, 0, TimeSpan.Zero);
        var schedule = ScheduleOccurrenceBuilder.Build(
            [
                new AgendaTaskDto
                {
                    Id = 35,
                    BoardId = 1,
                    WorkspaceId = 1,
                    WorkspaceName = "Workspace",
                    BoardName = "Board",
                    Title = "035 Triage customer note",
                    Category = "Closed",
                    ColumnName = "Closed",
                    StartAt = start,
                    EndAt = end,
                    DueAt = end,
                    RecurrenceKind = "Weekly",
                    RecurrenceInterval = 1,
                    ColorKey = "None"
                }
            ],
            new AgendaQuery
            {
                Scope = AgendaScope.Current,
                WorkspaceId = 1,
                From = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero),
                To = new DateTimeOffset(2026, 8, 2, 0, 0, 0, TimeSpan.Zero),
                DisplayMode = ScheduleDisplayMode.All
            });

        var occurrence = Assert.Single(schedule.Occurrences);
        Assert.Equal(ScheduleOccurrenceKind.WorkBlock, occurrence.Kind);
        Assert.True(occurrence.IsRecurring);
        Assert.False(occurrence.IsAllDay);
        Assert.Equal(start.AddDays(7), occurrence.StartsAt);
        Assert.Equal(end.AddDays(7), occurrence.EndsAt);
        Assert.Equal(new DateTimeOffset(2026, 8, 1, 8, 0, 0, TimeSpan.Zero), occurrence.TaskStartAt);
    }

    [Fact]
    public void ScheduleOccurrenceKind_SerializesAsStringAndReadsNumericPayloads()
    {
        var occurrence = new ScheduleOccurrenceDto
        {
            Kind = ScheduleOccurrenceKind.WorkBlock,
            StartsAt = new DateTimeOffset(2026, 7, 1, 13, 30, 0, TimeSpan.Zero),
            EndsAt = new DateTimeOffset(2026, 7, 1, 14, 30, 0, TimeSpan.Zero)
        };
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var json = JsonSerializer.Serialize(occurrence, options);
        Assert.Contains("\"kind\":\"WorkBlock\"", json);

        var numericPayload = json.Replace("\"WorkBlock\"", "2", StringComparison.Ordinal);
        var deserialized = JsonSerializer.Deserialize<ScheduleOccurrenceDto>(numericPayload, options);

        Assert.NotNull(deserialized);
        Assert.Equal(ScheduleOccurrenceKind.WorkBlock, deserialized!.Kind);
    }

    [Fact]
    public async Task Schedule_CurrentScope_NormalizesNonUtcRangeBeforeFiltering()
    {
        await using var fixture = await AgendaFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var localRangeStart = new DateTimeOffset(2026, 5, 18, 0, 0, 0, TimeSpan.FromHours(-4));

        var schedule = await subject.GetScheduleAsync(new AgendaQuery
        {
            Scope = AgendaScope.Current,
            WorkspaceId = fixture.WorkspaceOneId,
            From = localRangeStart,
            To = localRangeStart.AddDays(1),
            DisplayMode = ScheduleDisplayMode.DueTasks
        });

        Assert.Equal(localRangeStart.Offset, schedule.From.Offset);
        Assert.Equal(localRangeStart, schedule.From);
        Assert.Contains(schedule.Occurrences, occurrence => occurrence.Title == "Workspace one task");
    }

    [Fact]
    public async Task Schedule_WorkBlockRendersAsSingleRangeAtRequestedLocalOffset()
    {
        await using var fixture = await AgendaFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var localRangeStart = new DateTimeOffset(2026, 7, 5, 0, 0, 0, TimeSpan.FromHours(-4));

        var schedule = await subject.GetScheduleAsync(new AgendaQuery
        {
            Scope = AgendaScope.Current,
            WorkspaceId = fixture.WorkspaceOneId,
            From = localRangeStart,
            To = localRangeStart.AddDays(3),
            DisplayMode = ScheduleDisplayMode.WorkBlocks
        });

        var parts = schedule.Occurrences
            .Where(occurrence => occurrence.Title == "Local multi-day work block")
            .OrderBy(occurrence => occurrence.StartsAt)
            .ToList();

        var occurrence = Assert.Single(parts);
        Assert.False(occurrence.IsAllDay);
        Assert.Equal(occurrence.TaskStartAt, occurrence.StartsAt);
        Assert.Equal(occurrence.TaskEndAt, occurrence.EndsAt);
        Assert.Equal(new DateTimeOffset(2026, 7, 5, 8, 0, 0, TimeSpan.FromHours(-4)), occurrence.TaskStartAt);
        Assert.Equal(new DateTimeOffset(2026, 7, 7, 9, 0, 0, TimeSpan.FromHours(-4)), occurrence.TaskEndAt);
    }

    [Fact]
    public async Task Schedule_WorkBlockStoredInUtcRendersAsSingleDisplayOffsetRange()
    {
        await using var fixture = await AgendaFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var localRangeStart = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.FromHours(-4));

        var schedule = await subject.GetScheduleAsync(new AgendaQuery
        {
            Scope = AgendaScope.Current,
            WorkspaceId = fixture.WorkspaceOneId,
            From = localRangeStart,
            To = localRangeStart.AddDays(2),
            DisplayMode = ScheduleDisplayMode.All
        });

        var parts = schedule.Occurrences
            .Where(occurrence => occurrence.Title == "UTC stored multi-day work block")
            .OrderBy(occurrence => occurrence.StartsAt)
            .ToList();

        var occurrence = Assert.Single(parts);
        Assert.Equal(ScheduleOccurrenceKind.WorkBlock, occurrence.Kind);
        Assert.False(occurrence.IsAllDay);
        Assert.Equal(occurrence.TaskStartAt, occurrence.StartsAt);
        Assert.Equal(occurrence.TaskEndAt, occurrence.EndsAt);
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 13, 30, 0, TimeSpan.FromHours(-4)), occurrence.TaskStartAt);
        Assert.Equal(new DateTimeOffset(2026, 7, 2, 14, 30, 0, TimeSpan.FromHours(-4)), occurrence.TaskEndAt);
    }

    [Fact]
    public async Task Schedule_UtcMidnightDateOnlyDueRendersAsLocalAllDay()
    {
        await using var fixture = await AgendaFixture.CreateAsync();
        var subject = fixture.CreateSubject();
        var localRangeStart = new DateTimeOffset(2026, 7, 8, 0, 0, 0, TimeSpan.FromHours(-4));

        var schedule = await subject.GetScheduleAsync(new AgendaQuery
        {
            Scope = AgendaScope.Current,
            WorkspaceId = fixture.WorkspaceOneId,
            From = localRangeStart,
            To = localRangeStart.AddDays(1),
            DisplayMode = ScheduleDisplayMode.All
        });

        var occurrence = Assert.Single(schedule.Occurrences, item => item.Title == "UTC midnight date-only due");
        Assert.Equal(ScheduleOccurrenceKind.Due, occurrence.Kind);
        Assert.True(occurrence.IsAllDay);
        Assert.Equal(localRangeStart, occurrence.StartsAt);
        Assert.Equal(localRangeStart.AddDays(1), occurrence.EndsAt);
        Assert.NotEqual(new DateTimeOffset(2026, 7, 7, 20, 0, 0, TimeSpan.FromHours(-4)), occurrence.StartsAt);
    }

    [Fact]
    public void Schedule_AllMode_NextDayContinuationDoesNotRenderPreviousEveningDueMarker()
    {
        var start = new DateTimeOffset(2026, 6, 30, 20, 0, 0, TimeSpan.FromHours(-4));
        var end = new DateTimeOffset(2026, 7, 1, 14, 30, 0, TimeSpan.FromHours(-4));
        var rangeStart = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.FromHours(-4));
        var schedule = ScheduleOccurrenceBuilder.Build(
            [
                new AgendaTaskDto
                {
                    Id = 45,
                    BoardId = 1,
                    WorkspaceId = 1,
                    WorkspaceName = "Workspace",
                    BoardName = "Board",
                    Title = "Prepare scheduler polish",
                    Category = "Closed",
                    ColumnName = "Closed",
                    StartAt = start,
                    EndAt = end,
                    DueAt = end,
                    ColorKey = "None"
                }
            ],
            new AgendaQuery
            {
                Scope = AgendaScope.Current,
                WorkspaceId = 1,
                From = rangeStart,
                To = rangeStart.AddDays(1),
                DisplayMode = ScheduleDisplayMode.All
            });

        var occurrence = Assert.Single(schedule.Occurrences);
        Assert.Equal(ScheduleOccurrenceKind.WorkBlock, occurrence.Kind);
        Assert.Equal(start, occurrence.StartsAt);
        Assert.Equal(end, occurrence.EndsAt);
        Assert.False(occurrence.IsAllDay);
        Assert.Equal(start, occurrence.TaskStartAt);
        Assert.Equal(end, occurrence.TaskDueAt);
        Assert.Equal(end, occurrence.TaskEndAt);
        Assert.DoesNotContain(schedule.Occurrences, item => item.Kind == ScheduleOccurrenceKind.Due);
    }

    [Fact]
    public async Task Schedule_LegacyNullTaskFields_DoNotFailOccurrenceGeneration()
    {
        var dueAt = new DateTimeOffset(2026, 5, 18, 9, 0, 0, TimeSpan.Zero);
        var schedule = ScheduleOccurrenceBuilder.Build(
            [
                new AgendaTaskDto
                {
                    Id = 99,
                    BoardId = 1,
                    WorkspaceId = 1,
                    WorkspaceName = "Workspace",
                    BoardName = "Board",
                    Title = "Legacy nullable task",
                    Category = null!,
                    ColumnName = null!,
                    Description = null!,
                    Tags = null!,
                    ColorKey = null!,
                    RecurrenceKind = null!,
                    DueAt = dueAt
                }
            ],
            new AgendaQuery
        {
            Scope = AgendaScope.Current,
            WorkspaceId = 1,
            From = dueAt.AddHours(-1),
            To = dueAt.AddHours(1),
            DisplayMode = ScheduleDisplayMode.DueTasks
        });

        var occurrence = Assert.Single(schedule.Occurrences, item => item.Title == "Legacy nullable task");
        Assert.Equal(string.Empty, occurrence.DescriptionPreview);
        Assert.Equal(string.Empty, occurrence.Tags);
        Assert.Equal("None", occurrence.RecurrenceKind);
    }

    [Fact]
    public async Task Schedule_ExpandsMonthlyRecurrenceByClampingInvalidMonthDays()
    {
        await using var fixture = await AgendaFixture.CreateAsync();
        var subject = fixture.CreateSubject();

        var schedule = await subject.GetScheduleAsync(new AgendaQuery
        {
            Scope = AgendaScope.Current,
            WorkspaceId = fixture.WorkspaceOneId,
            From = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero),
            To = new DateTimeOffset(2026, 3, 2, 0, 0, 0, TimeSpan.Zero),
            DisplayMode = ScheduleDisplayMode.DueTasks
        });

        var occurrence = Assert.Single(schedule.Occurrences, item => item.Title == "Month end recurring");
        Assert.Equal(new DateTimeOffset(2026, 2, 28, 10, 0, 0, TimeSpan.Zero), occurrence.StartsAt);
    }

    private sealed class AgendaFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly TestDbContextFactory _factory;
        private readonly int _accountId;

        private AgendaFixture(
            SqliteConnection connection,
            TestDbContextFactory factory,
            int accountId,
            int workspaceOneId,
            int workspaceTwoId)
        {
            _connection = connection;
            _factory = factory;
            _accountId = accountId;
            WorkspaceOneId = workspaceOneId;
            WorkspaceTwoId = workspaceTwoId;
        }

        public DateTimeOffset Today { get; } = new(2026, 5, 18, 0, 0, 0, TimeSpan.Zero);

        public int WorkspaceOneId { get; }

        public int WorkspaceTwoId { get; }

        public CanonicalAgendaTestReader CreateSubject() => new(_factory, _accountId);

        public async Task AddTaskAsync(string title, string priority)
        {
            await using var db = await _factory.CreateDbContextAsync();
            var boardId = await db.Boards
                .Where(board => board.WorkspaceId == WorkspaceOneId)
                .Select(board => board.Id)
                .SingleAsync();
            db.Tasks.Add(new TaskEntity
            {
                BoardId = boardId,
                Title = title,
                Category = "Open",
                ColorKey = priority
            });
            await db.SaveChangesAsync();
        }

        public static async Task<AgendaFixture> CreateAsync()
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<KanbanDbContext>()
                .UseSqlite(connection)
                .Options;
            var factory = new TestDbContextFactory(options);
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.EnsureCreatedAsync();
            foreach (var command in CollectionRevisionTriggersV1.Create(db.Database.ProviderName!))
                await db.Database.ExecuteSqlRawAsync(command);
            foreach (var command in TaskDueSortSqlV1.Create(db.Database.ProviderName!))
                await db.Database.ExecuteSqlRawAsync(command);

            var workspaceOne = new WorkspaceEntity { Name = "Workspace One", Slug = "workspace-one" };
            var workspaceTwo = new WorkspaceEntity { Name = "Workspace Two", Slug = "workspace-two" };
            var account = new UserProfileEntity { Provider = "agenda-test", SubjectId = Guid.NewGuid().ToString() };
            db.UserProfiles.Add(account);
            db.Workspaces.AddRange(workspaceOne, workspaceTwo);
            await db.SaveChangesAsync();
            db.WorkspaceMembers.AddRange(
                new WorkspaceMemberEntity { WorkspaceId = workspaceOne.Id, UserProfileId = account.Id },
                new WorkspaceMemberEntity { WorkspaceId = workspaceTwo.Id, UserProfileId = account.Id });

            var boardOne = new BoardEntity { Name = "Board One", WorkspaceId = workspaceOne.Id };
            var boardTwo = new BoardEntity { Name = "Board Two", WorkspaceId = workspaceTwo.Id };
            var listOne = new TaskListEntity { Name = "List One", NormalizedName = "list-one", WorkspaceId = workspaceOne.Id };
            var listTwo = new TaskListEntity { Name = "List Two", NormalizedName = "list-two", WorkspaceId = workspaceTwo.Id };
            db.Boards.AddRange(boardOne, boardTwo);
            db.Lists.AddRange(listOne, listTwo);
            await db.SaveChangesAsync();

            var today = new DateTimeOffset(2026, 5, 18, 9, 0, 0, TimeSpan.Zero);
            db.Tasks.AddRange(
                new TaskEntity { BoardId = boardOne.Id, Title = "Workspace one task", Category = "Open", DueAt = today, ColorKey = "High" },
                new TaskEntity { BoardId = boardOne.Id, Title = "Workspace one work block", Category = "Open", StartAt = today.AddHours(1), EndAt = today.AddHours(2), ColorKey = "Medium" },
                new TaskEntity { BoardId = boardOne.Id, Title = "Local multi-day work block", Category = "Open", StartAt = new DateTimeOffset(2026, 7, 5, 8, 0, 0, TimeSpan.FromHours(-4)), EndAt = new DateTimeOffset(2026, 7, 7, 9, 0, 0, TimeSpan.FromHours(-4)), ColorKey = "Medium" },
                new TaskEntity { BoardId = boardOne.Id, Title = "UTC stored multi-day work block", Category = "Open", StartAt = new DateTimeOffset(2026, 7, 1, 17, 30, 0, TimeSpan.Zero), EndAt = new DateTimeOffset(2026, 7, 2, 18, 30, 0, TimeSpan.Zero), DueAt = new DateTimeOffset(2026, 7, 2, 18, 30, 0, TimeSpan.Zero), ColorKey = "Medium" },
                new TaskEntity { BoardId = boardOne.Id, Title = "UTC midnight date-only due", Category = "Open", DueAt = new DateTimeOffset(2026, 7, 8, 0, 0, 0, TimeSpan.Zero), ColorKey = "Low" },
                new TaskEntity { BoardId = boardOne.Id, Title = "Month end recurring", Category = "Open", DueAt = new DateTimeOffset(2026, 1, 31, 10, 0, 0, TimeSpan.Zero), ColorKey = "Low", RecurrenceKind = "Monthly", RecurrenceInterval = 1 },
                new TaskEntity { BoardId = boardTwo.Id, Title = "Workspace two task", Category = "Open", DueAt = today, ColorKey = "Low" });
            db.ListItems.AddRange(
                new TaskListItemEntity { ListId = listOne.Id, Title = "Workspace one item", DueAt = today },
                new TaskListItemEntity { ListId = listTwo.Id, Title = "Workspace two item", DueAt = today });
            await db.SaveChangesAsync();

            return new AgendaFixture(connection, factory, account.Id, workspaceOne.Id, workspaceTwo.Id);
        }

        public ValueTask DisposeAsync() => _connection.DisposeAsync();
    }

    private sealed class TestDbContextFactory(DbContextOptions<KanbanDbContext> options) : IDbContextFactory<KanbanDbContext>
    {
        public KanbanDbContext CreateDbContext() => new(options);

        public ValueTask<KanbanDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromResult(CreateDbContext());
    }

    private static DateTimeOffset StartOfDay(DateTimeOffset value) =>
        new(value.Year, value.Month, value.Day, 0, 0, 0, value.Offset);
}
