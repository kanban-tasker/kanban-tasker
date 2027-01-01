using KanbanTasker.Presentation.Models;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using System.Collections.ObjectModel;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class ListsViewModelTagTests
{
    [Fact]
    public async Task CopyToBoardCapturesLocalBoardAdapterBeforeQueuedDestinationReads()
    {
        var item = new TaskListItemDto { Id = 10, ListId = 1, Title = "Copy source" };
        var lists = new FakeListServices(item);
        var localBoards = new FakeBoardServices
        {
            Boards = [new BoardDto { Id = 7 }],
            Columns = [new ColumnDto { ColumnName = "Local destination" }]
        };
        var ambient = new FakeBoardServices
        {
            CapturedService = localBoards,
            BeforeRead = () => throw new InvalidOperationException("Ambient replacement mode must never be read."),
            BeforeColumns = () => throw new InvalidOperationException("Ambient replacement mode must never be read.")
        };
        var subject = CreateSubject(lists, new FakeTagCatalogService(), ambient);
        await subject.InitializeAsync();
        await subject.ConvertItemToTaskAsync(item);
        Assert.Equal(1, ambient.CaptureCount);
        Assert.Equal(0, ambient.ReadCount);
        Assert.Equal((1, 10, 7, "Local destination"), lists.LastCopy);
    }

    [Fact]
    public async Task CopyToBoard_RunsCloudReadsAndWriteOffTheCallingContext()
    {
        var item = new TaskListItemDto { Id = 10, ListId = 1, Title = "Copy source" };
        var lists = new FakeListServices(item);
        var boards = new FakeBoardServices
        {
            Boards = [new BoardDto { Id = 7 }],
            Columns = [new ColumnDto { ColumnName = "Backlog" }],
            BeforeRead = () => Assert.Null(SynchronizationContext.Current),
            BeforeColumns = () => Assert.Null(SynchronizationContext.Current)
        };
        lists.BeforeConvert = () => Assert.Null(SynchronizationContext.Current);
        var subject = CreateSubject(lists, new FakeTagCatalogService(), boards);
        await subject.InitializeAsync();

        await InvokeFromUiContext(() => subject.ConvertItemToTaskAsync(item));

        Assert.Equal((1, 10, 7, "Backlog"), lists.LastCopy);
        Assert.Equal(1, lists.CopyCount);
        Assert.Equal("Item copied to board task.", subject.StatusText);
        Assert.False(subject.IsBusy);
        Assert.Equal("Copy source", item.Title);
        Assert.False(item.IsCompleted);
        Assert.Single(lists.GetItems(1));
    }

    [Theory]
    [InlineData("max_tasks", "Task limit reached")]
    [InlineData("max_lists", "List limit reached")]
    [InlineData("max_list_items", "List item limit reached")]
    public async Task CopyToBoard_QuotaFailureRequestsPlanPromptAndKeepsEditor(string code, string title)
    {
        var item = new TaskListItemDto { Id = 10, ListId = 1, Title = "Copy source" };
        var lists = new FakeListServices(item)
        {
            CopyResult = new(new TaskDto()) { Success = false, ErrorCode = code, ErrorMessage = "Quota reached." }
        };
        var subject = CreateSubject(lists, new FakeTagCatalogService(), new FakeBoardServices
        {
            Boards = [new BoardDto { Id = 7 }]
        });
        await subject.InitializeAsync();
        subject.OpenItemEditor(item);

        await subject.ConvertEditorItemAsync();

        Assert.True(subject.IsEditorOpen);
        Assert.True(subject.HasPendingPlanLimit);
        var prompt = subject.TakePendingPlanLimit();
        Assert.NotNull(prompt);
        Assert.Equal(title, prompt.Title);
        Assert.False(subject.HasPendingPlanLimit);
        Assert.Equal("Quota reached.", subject.StatusText);
        Assert.Equal(1, lists.CopyCount);
        Assert.Single(lists.GetItems(1));
    }

    [Fact]
    public async Task CopyToBoard_RetryNotifiesThatPendingQuotaWasCleared()
    {
        var item = new TaskListItemDto { Id = 10, ListId = 1, Title = "Copy source" };
        var lists = new FakeListServices(item)
        {
            CopyResult = new(new TaskDto()) { Success = false, ErrorCode = "max_tasks" }
        };
        var subject = CreateSubject(lists, new FakeTagCatalogService(), new FakeBoardServices
        {
            Boards = [new BoardDto { Id = 7 }]
        });
        await subject.InitializeAsync();
        await subject.ConvertItemToTaskAsync(item);
        Assert.True(subject.HasPendingPlanLimit);
        var states = new List<bool>();
        subject.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(subject.HasPendingPlanLimit)) states.Add(subject.HasPendingPlanLimit);
        };
        lists.CopyResult = new(new TaskDto { Id = 42 }) { Success = true };

        await subject.ConvertItemToTaskAsync(item);

        Assert.Equal([false], states);
        Assert.False(subject.HasPendingPlanLimit);
        Assert.Equal("Item copied to board task.", subject.StatusText);
    }

    [Fact]
    public async Task CopyToBoard_FailedResultKeepsEditorAndDoesNotReportSuccess()
    {
        var item = new TaskListItemDto { Id = 10, ListId = 1, Title = "Copy source" };
        var lists = new FakeListServices(item)
        {
            CopyResult = new(new TaskDto()) { Success = false, ErrorMessage = "Task limit reached." }
        };
        var subject = CreateSubject(lists, new FakeTagCatalogService(), new FakeBoardServices
        {
            Boards = [new BoardDto { Id = 7 }]
        });
        await subject.InitializeAsync();
        subject.OpenItemEditor(item);

        await subject.ConvertEditorItemAsync();

        Assert.True(subject.IsEditorOpen);
        Assert.Equal("Task limit reached.", subject.StatusText);
        Assert.Equal(1, lists.CopyCount);
        Assert.False(subject.IsBusy);
    }

    [Theory]
    [InlineData("boards")]
    [InlineData("columns")]
    [InlineData("copy")]
    public async Task CopyToBoard_UnavailableCloudKeepsEditorAndAllowsRecovery(string stage)
    {
        var item = new TaskListItemDto { Id = 10, ListId = 1, Title = "Copy source" };
        Action fail = () => throw new CloudSessionRefreshUnavailableException("Wait, then refresh.");
        var lists = new FakeListServices(item) { BeforeConvert = stage == "copy" ? fail : null };
        var boards = new FakeBoardServices
        {
            Boards = [new BoardDto { Id = 7 }],
            BeforeRead = stage == "boards" ? fail : null,
            BeforeColumns = stage == "columns" ? fail : null
        };
        var subject = CreateSubject(lists, new FakeTagCatalogService(), boards);
        await subject.InitializeAsync();
        subject.OpenItemEditor(item);

        await subject.ConvertEditorItemAsync();

        Assert.True(subject.HasLoadError);
        Assert.True(subject.IsEditorOpen);
        Assert.False(subject.IsBusy);
        Assert.Equal("Wait, then refresh.", subject.StatusText);
        Assert.Equal(stage == "copy" ? 1 : 0, lists.CopyCount);
    }

    [Fact]
    public async Task CopyToBoard_NoDestinationDoesNotWriteOrCloseEditor()
    {
        var item = new TaskListItemDto { Id = 10, ListId = 1 };
        var lists = new FakeListServices(item);
        var subject = CreateSubject(lists, new FakeTagCatalogService());
        await subject.InitializeAsync();
        subject.OpenItemEditor(item);

        await subject.ConvertEditorItemAsync();

        Assert.Equal(0, lists.CopyCount);
        Assert.True(subject.IsEditorOpen);
        Assert.Contains("Create a board", subject.StatusText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyToBoard_OverlappingClickAndChangedListDoNotCopy(bool reselectOriginal)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var item = new TaskListItemDto { Id = 10, ListId = 1 };
        var lists = new FakeListServices(item);
        var boards = new FakeBoardServices
        {
            Boards = [new BoardDto { Id = 7 }],
            BeforeRead = () => { entered.TrySetResult(); Assert.True(release.Wait(TimeSpan.FromSeconds(5))); }
        };
        var subject = CreateSubject(lists, new FakeTagCatalogService(), boards);
        await subject.InitializeAsync();
        Task? copy = null;
        try
        {
            copy = subject.ConvertItemToTaskAsync(item);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(subject.IsBusy);
            await subject.ConvertItemToTaskAsync(item);
            subject.CurrentList = new TaskListDto { Id = 2, Name = "Other list" };
            if (reselectOriginal) subject.CurrentList = subject.Lists.Single(list => list.Id == 1);
        }
        finally
        {
            release.Set();
            if (copy != null) await copy;
        }

        Assert.Equal(1, boards.ReadCount);
        Assert.Equal(0, lists.CopyCount);
        Assert.False(subject.IsBusy);
    }

    private static Task InvokeFromUiContext(Func<Task> action)
    {
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
            return action();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public async Task CopyToBoard_SuccessClosesOnlyTheOriginalEditor()
    {
        var item = new TaskListItemDto { Id = 10, ListId = 1 };
        var lists = new FakeListServices(item);
        var subject = CreateSubject(lists, new FakeTagCatalogService(), new FakeBoardServices
        {
            Boards = [new BoardDto { Id = 7 }]
        });
        await subject.InitializeAsync();
        subject.OpenItemEditor(item);

        await subject.ConvertEditorItemAsync();

        Assert.False(subject.IsEditorOpen);
        Assert.Equal(1, lists.CopyCount);
        Assert.Null(lists.LastCopy.Column);
    }

    [Fact]
    public async Task CopyToBoard_InvalidOrUnselectedSourceDoesNotReadOrWrite()
    {
        var boards = new FakeBoardServices { Boards = [new BoardDto { Id = 7 }] };
        var lists = new FakeListServices();
        var subject = CreateSubject(lists, new FakeTagCatalogService(), boards);

        await subject.ConvertItemToTaskAsync(new TaskListItemDto { Id = 10, ListId = 1 });
        await subject.InitializeAsync();
        await subject.ConvertItemToTaskAsync(new TaskListItemDto { Id = 10, ListId = 2 });
        await subject.ConvertItemToTaskAsync(new TaskListItemDto { Id = 0, ListId = 1 });

        Assert.Equal(0, boards.ReadCount);
        Assert.Equal(0, lists.CopyCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BindingCurrentCompletionState_DoesNotMutateOrRefresh(bool completed)
    {
        var item = new TaskListItemDto { Id = 10, ListId = 1, IsCompleted = completed };
        var lists = new FakeListServices(item);
        var subject = CreateSubject(lists, new FakeTagCatalogService());
        await subject.InitializeAsync();
        var reads = lists.ItemReadCount;

        await subject.ToggleItemAsync(item, completed);

        Assert.Equal(0, lists.ToggleCount);
        Assert.Equal(reads, lists.ItemReadCount);
    }

    [Fact]
    public async Task CompletionAndRebinding_UseOneMutationAndOneRefresh()
    {
        var item = new TaskListItemDto { Id = 10, ListId = 1 };
        var lists = new FakeListServices(item);
        var subject = CreateSubject(lists, new FakeTagCatalogService());
        await subject.InitializeAsync();
        var reads = lists.ItemReadCount;

        await subject.ToggleItemAsync(item, true);
        var refreshed = Assert.Single(Assert.Single(subject.ItemGroups).Items).Item;
        await subject.ToggleItemAsync(refreshed, true);

        Assert.True(refreshed.IsCompleted);
        Assert.Equal(1, lists.ToggleCount);
        Assert.Equal(reads + 1, lists.ItemReadCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletionRateLimit_ShowsRecoveryAndDoesNotRepeatMutation(bool duringRefresh)
    {
        var item = new TaskListItemDto { Id = 10, ListId = 1 };
        var lists = new FakeListServices(item);
        var subject = CreateSubject(lists, new FakeTagCatalogService());
        await subject.InitializeAsync();
        var failure = new CloudSessionRefreshUnavailableException("Too many requests. Please wait, then refresh.");
        if (duringRefresh) lists.ItemReadException = failure;
        else lists.ToggleException = failure;

        await subject.ToggleItemAsync(item, true);

        Assert.True(subject.HasLoadError);
        Assert.Contains("Too many requests", subject.LoadErrorMessage);
        Assert.False(subject.IsBusy);
        Assert.Equal(1, lists.ToggleCount);
        lists.ItemReadException = null;
        lists.ToggleException = null;
        await subject.RefreshAsync();
        Assert.False(subject.HasLoadError);
        Assert.Equal(duringRefresh, Assert.Single(Assert.Single(subject.ItemGroups).Items).Item.IsCompleted);
        Assert.Equal(1, lists.ToggleCount);
    }

    [Fact]
    public async Task InitialLoadAndCatalogRefresh_UpdateChipsWithoutChangingItemOrDraft()
    {
        var item = new TaskListItemDto
        {
            Id = 10,
            ListId = 1,
            Title = "Release",
            Tags = "Design, Legacy"
        };
        var lists = new FakeListServices(item);
        var tags = new FakeTagCatalogService(
            new TaskTagDto { Id = 1, Name = "Design", ColorHex = "#22C55E" });
        var subject = CreateSubject(lists, tags);

        await subject.InitializeAsync();

        var firstCard = Assert.Single(Assert.Single(subject.ItemGroups).Items);
        Assert.Same(item, firstCard.Item);
        Assert.Equal("#22C55E", firstCard.TagChips[0].ColorHex);
        Assert.Equal(ListItemCard.FallbackTagColorHex, firstCard.TagChips[1].ColorHex);

        subject.OpenItemEditor(item);
        Assert.Equal("#22C55E", subject.EditorItemTagChips[0].ColorHex);
        Assert.Equal(ListItemCard.FallbackTagColorHex, subject.EditorItemTagChips[1].ColorHex);

        subject.ApplyEditorItemTags(["Design", "Draft only"]);
        tags.Tags =
        [
            new TaskTagDto { Id = 1, Name = "Design", ColorHex = "#EF4444" }
        ];

        await subject.RefreshTagCatalogAsync();

        var refreshedCard = Assert.Single(Assert.Single(subject.ItemGroups).Items);
        Assert.Same(item, refreshedCard.Item);
        Assert.Equal("#EF4444", refreshedCard.TagChips[0].ColorHex);
        Assert.Equal("Design, Draft only", subject.EditorItemTags);
        Assert.Equal("#EF4444", subject.EditorItemTagChips[0].ColorHex);
        Assert.Equal(ListItemCard.FallbackTagColorHex, subject.EditorItemTagChips[1].ColorHex);
    }

    [Fact]
    public async Task CatalogFailure_DoesNotPreventItemsAndTagsFromDisplaying()
    {
        var item = new TaskListItemDto
        {
            Id = 10,
            ListId = 1,
            Title = "Release",
            Tags = "Visible"
        };
        var tags = new FakeTagCatalogService { LoadException = new InvalidOperationException("Unavailable") };
        var subject = CreateSubject(new FakeListServices(item), tags);

        await subject.InitializeAsync();

        var card = Assert.Single(Assert.Single(subject.ItemGroups).Items);
        Assert.Equal("Visible", Assert.Single(card.TagChips).Name);
        Assert.Equal(ListItemCard.FallbackTagColorHex, card.TagChips[0].ColorHex);
    }

    [Fact]
    public async Task SavingItem_RebuildsVisibleTagChips()
    {
        var item = new TaskListItemDto { Id = 10, ListId = 1, Title = "Release" };
        var subject = CreateSubject(
            new FakeListServices(item),
            new FakeTagCatalogService(
                new TaskTagDto { Id = 1, Name = "Backend", ColorHex = "#4F8EF7" }));
        await subject.InitializeAsync();
        item.Tags = "Backend";

        await subject.SaveItemAsync(item);

        var card = Assert.Single(Assert.Single(subject.ItemGroups).Items);
        Assert.Equal("Backend", Assert.Single(card.TagChips).Name);
        Assert.Equal("#4F8EF7", card.TagChips[0].ColorHex);
    }

    [Fact]
    public void ExistingDueAt_IsSplitIntoEditableLocalDateAndTime()
    {
        var localDateTime = DateTime.SpecifyKind(
            DateTime.Today.AddDays(2).AddHours(14).AddMinutes(35),
            DateTimeKind.Unspecified);
        var dueAt = new DateTimeOffset(localDateTime, TimeZoneInfo.Local.GetUtcOffset(localDateTime));
        var item = new TaskListItemDto { Id = 10, ListId = 1, Title = "Release", DueAt = dueAt };
        var subject = CreateSubject(new FakeListServices(item), new FakeTagCatalogService());

        subject.OpenItemEditor(item);

        Assert.Equal(dueAt.Date, subject.EditorItemDueDate?.Date);
        Assert.Equal(new TimeSpan(14, 35, 0), subject.EditorItemDueTime);
        Assert.Equal(dueAt, subject.EditorItemDueAt);
        Assert.True(subject.HasEditorItemDueDate);
    }

    [Fact]
    public void ExistingDueAt_PreservesStoredPrecisionUntilTimeIsEdited()
    {
        var localDateTime = DateTime.SpecifyKind(
            DateTime.Today.AddDays(2).AddHours(14).AddMinutes(35).AddSeconds(42),
            DateTimeKind.Unspecified);
        var dueAt = new DateTimeOffset(localDateTime, TimeZoneInfo.Local.GetUtcOffset(localDateTime));
        var item = new TaskListItemDto { Id = 10, ListId = 1, Title = "Release", DueAt = dueAt };
        var subject = CreateSubject(new FakeListServices(item), new FakeTagCatalogService());

        subject.OpenItemEditor(item);

        Assert.Equal(new TimeSpan(14, 35, 0), subject.EditorItemDueTime);
        Assert.Equal(dueAt, subject.EditorItemDueAt);
    }

    [Fact]
    public void NewDueDate_UsesExplicitTimeAndLocalOffset()
    {
        var subject = CreateSubject(new FakeListServices(), new FakeTagCatalogService());
        var dueDate = DateTime.SpecifyKind(DateTime.Today.AddDays(3), DateTimeKind.Unspecified);
        subject.EditorItemDueDate = new DateTimeOffset(dueDate, TimeZoneInfo.Local.GetUtcOffset(dueDate));
        subject.EditorItemDueTime = new TimeSpan(17, 30, 0);

        var expectedLocal = dueDate.AddHours(17).AddMinutes(30);
        var expected = new DateTimeOffset(expectedLocal, TimeZoneInfo.Local.GetUtcOffset(expectedLocal));

        Assert.Equal(expected, subject.EditorItemDueAt);
    }

    [Fact]
    public void ItemPickerUsesTheCorrectDayOnTheFirstAfternoonOfDaylightSaving()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        var subject = new ListsViewModel(new FakeListServices(), new FakeBoardServices(),
            new FakeWorkspaceSelectionService(), new FakeTagCatalogService(), editorTimeZone: zone);
        var due = new DateTimeOffset(2026, 3, 8, 19, 30, 12, TimeSpan.Zero);
        subject.EditorItemDueAt = due;
        Assert.Equal(due.Date, TimeZoneInfo.ConvertTime(subject.EditorItemDueDate!.Value, zone).Date);
        Assert.Equal(new TimeSpan(15, 30, 0), subject.EditorItemDueTime);
        Assert.Equal(due, subject.EditorItemDueAt);
    }

    [Fact]
    public void NoDueDate_UsesFivePmAsTheNextSelectionDefault()
    {
        var subject = CreateSubject(new FakeListServices(), new FakeTagCatalogService());

        subject.EditorItemDueAt = null;

        Assert.Null(subject.EditorItemDueDate);
        Assert.Null(subject.EditorItemDueAt);
        Assert.False(subject.HasEditorItemDueDate);
        Assert.Equal(TimeSpan.FromHours(17), subject.EditorItemDueTime);
    }

    private static ListsViewModel CreateSubject(
        FakeListServices lists,
        FakeTagCatalogService tags,
        FakeBoardServices? boards = null) =>
        new(
            lists,
            boards ?? new FakeBoardServices(),
            new FakeWorkspaceSelectionService(),
            tags);

    private sealed class FakeTagCatalogService(params TaskTagDto[] tags) : IWorkspaceTagCatalogService
    {
        public IReadOnlyList<TaskTagDto> Tags { get; set; } = tags;
        public Exception? LoadException { get; init; }
        public int ReadCount { get; private set; }

        public Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(
            int workspaceId,
            CancellationToken cancellationToken = default)
        {
            ReadCount++;
            return LoadException == null
                ? Task.FromResult(Tags)
                : Task.FromException<IReadOnlyList<TaskTagDto>>(LoadException);
        }

        public Task<TaskTagDto> SaveTagAsync(
            int workspaceId,
            TaskTagDto tag,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteTagAsync(
            int workspaceId,
            int tagId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeListServices(params TaskListItemDto[] items) : IListServices, KanbanTasker.Presentation.Services.IClientLocalListScopeFactory
    {
        public IListServices? CapturedService { get; set; }
        public Func<TaskListDto, RowOpResult<TaskListDto>>? SaveListOverride { get; set; }
        public int ListSaveCount { get; private set; }
        public int SaveCount { get; private set; }
        public int ReorderCount { get; private set; }
        public IListServices CaptureLocalWorkspace(int workspaceId) => CapturedService ?? this;
        private readonly List<TaskListItemDto> _items = [.. items];
        public List<TaskListDto> Lists { get; } = [new() { Id = 1, Name = "List" }];
        public int ToggleCount { get; private set; }
        public int ItemReadCount { get; private set; }
        public int CatalogReadCount { get; private set; }
        public Exception? CatalogReadException { get; set; }
        public Exception? ItemReadException { get; set; }
        public Exception? ToggleException { get; set; }
        public Action? BeforeConvert { get; set; }
        public Action? BeforeLists { get; set; }
        public Action? BeforeItems { get; set; }
        public Action? AfterItemSave { get; set; }
        public int CopyCount { get; private set; }
        public (int ListId, int ItemId, int BoardId, string? Column) LastCopy { get; private set; }
        public RowOpResult<TaskDto> CopyResult { get; set; } = new(new TaskDto { Id = 42 }) { Success = true };

        public List<TaskListDto> GetLists(bool includeItems = true)
        {
            CatalogReadCount++;
            BeforeLists?.Invoke();
            if (CatalogReadException is not null) throw CatalogReadException;
            return [.. Lists];
        }

        public TaskListDto? GetList(int listId, bool includeItems = true) =>
            Lists.FirstOrDefault(list => list.Id == listId);

        public RowOpResult<TaskListDto> SaveList(TaskListDto list)
        {
            ListSaveCount++;
            return SaveListOverride?.Invoke(list) ?? new(list) { Success = true };
        }

        public RowOpResult ArchiveList(int listId) => new() { Success = true };

        public List<TaskListItemDto> GetItems(int listId, TaskListItemSearchOptions? options = null)
        {
            ItemReadCount++;
            BeforeItems?.Invoke();
            if (ItemReadException != null) throw ItemReadException;
            return [.. _items.Where(item => item.ListId == listId)];
        }

        public TaskListItemDto? GetItem(int listId, int itemId) =>
            _items.FirstOrDefault(item => item.ListId == listId && item.Id == itemId);

        public RowOpResult<TaskListItemDto> SaveItem(TaskListItemDto item)
        {
            SaveCount++;
            var index = _items.FindIndex(existing => existing.Id == item.Id);
            if (index >= 0)
            {
                _items[index] = item;
            }
            else
            {
                _items.Add(item);
            }

            AfterItemSave?.Invoke();
            return new RowOpResult<TaskListItemDto>(item) { Success = true };
        }

        public RowOpResult ArchiveItem(int listId, int itemId) => new() { Success = true };

        public RowOpResult<TaskListItemDto> ToggleItem(int listId, int itemId, bool isCompleted)
        {
            ToggleCount++;
            if (ToggleException != null) throw ToggleException;
            var item = _items.Single(item => item.Id == itemId);
            item.IsCompleted = isCompleted;
            return new(item) { Success = true };
        }

        public RowOpResult ReorderItems(int listId, IReadOnlyList<int> orderedItemIds)
        {
            ReorderCount++;
            return new() { Success = true };
        }

        public RowOpResult<TaskDto> ConvertItemToTask(int listId, int itemId, int boardId, string? columnName)
        {
            CopyCount++;
            LastCopy = (listId, itemId, boardId, columnName);
            BeforeConvert?.Invoke();
            return CopyResult;
        }

        public RowOpResult<TaskListItemDto> ConvertTaskToItem(int listId, int taskId) =>
            new(new TaskListItemDto()) { Success = true };
    }

    private sealed class FakeBoardServices : IBoardServices, KanbanTasker.Presentation.Services.IClientLocalBoardScopeFactory
    {
        public IBoardServices? CapturedService { get; init; }
        public int CaptureCount { get; private set; }
        public IBoardServices CaptureLocalWorkspace(int workspaceId)
        {
            Assert.Equal(5, workspaceId);
            CaptureCount++;
            return CapturedService ?? this;
        }
        public List<BoardDto> Boards { get; init; } = [];
        public List<ColumnDto> Columns { get; init; } = [];
        public Action? BeforeRead { get; init; }
        public Action? BeforeColumns { get; init; }
        public int ReadCount { get; private set; }
        public RowOpResult<BoardDto> SaveBoard(BoardDto board) => throw new NotSupportedException();
        public RowOpResult DeleteBoard(int boardId) => throw new NotSupportedException();
        public RowOpResult DeleteBoards(IReadOnlyList<int> boardIds) => throw new NotSupportedException();
        public List<BoardDto> GetBoards()
        {
            ReadCount++;
            BeforeRead?.Invoke();
            return Boards;
        }
        public RowOpResult<BoardDto> ValidateBoard(RowOpResult<BoardDto> result) => result;
        public RowOpResult CreateColumns(int boardId) => throw new NotSupportedException();
        public RowOpResult<ColumnDto> SaveColumn(ColumnDto column) => throw new NotSupportedException();
        public List<ColumnDto> GetColumns(int boardId)
        {
            BeforeColumns?.Invoke();
            return Columns;
        }
        public ColumnDto CreateColumn(ColumnDto column) => throw new NotSupportedException();
        public RowOpResult DeleteColumn(ColumnDto column) => throw new NotSupportedException();
        public RowOpResult UpdateColumnIndex(ColumnDto column) => throw new NotSupportedException();
        public RowOpResult ReorderColumns(int boardId, IReadOnlyList<int> orderedColumnIds) => throw new NotSupportedException();
    }

    private sealed class FakeWorkspaceSelectionService : IWorkspaceSelectionService
    {
        public event EventHandler? SelectedWorkspaceChanged
        {
            add { }
            remove { }
        }
        public ObservableCollection<WorkspaceDto> Workspaces { get; } =
        [
            new WorkspaceDto { Id = 5, Name = "Workspace" }
        ];
        public WorkspaceDto? SelectedWorkspace => Workspaces.FirstOrDefault();
        public int? CurrentWorkspaceId => SelectedWorkspace?.Id;
        public bool IsLoaded => true;
        public bool IsBusy => false;
        public bool IsSignInRequired => false;
        public bool IsAccessEnded => false;
        public string StatusText => string.Empty;
        public string? LastOperationErrorCode => null;
        public Task InitializeAsync(bool force = false) => Task.CompletedTask;
        public Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(bool includeArchived) =>
            Task.FromResult<IReadOnlyList<WorkspaceDto>>([.. Workspaces]);
        public Task SelectWorkspaceAsync(WorkspaceDto? workspace) => Task.CompletedTask;
        public Task<WorkspaceDto?> CreateWorkspaceAsync(string name, string? description) =>
            Task.FromResult<WorkspaceDto?>(null);
        public Task<WorkspaceDto?> UpdateWorkspaceAsync(int workspaceId, string name, string? description) =>
            Task.FromResult<WorkspaceDto?>(null);
        public Task<bool> ArchiveWorkspaceAsync(int workspaceId) => Task.FromResult(false);
        public Task<WorkspaceDto?> RestoreWorkspaceAsync(int workspaceId) =>
            Task.FromResult<WorkspaceDto?>(null);
        public Task<WorkspaceDto?> RenameSelectedWorkspaceAsync(string name, string? description) =>
            Task.FromResult(SelectedWorkspace);
        public Task<bool> ArchiveSelectedWorkspaceAsync() => Task.FromResult(false);
    }
}
