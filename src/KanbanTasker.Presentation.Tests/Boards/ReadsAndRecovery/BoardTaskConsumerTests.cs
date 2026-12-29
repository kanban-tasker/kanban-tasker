using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Models.KanbanBoard;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;
using System.Reflection;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Fact]
    public async Task ReattachingPagedBoardRequestsRetainedTaskViewportWithoutReplacingCards()
    {
        var reads = 0;
        var model = PagedBoardModel(taskRead: _ =>
        {
            reads++;
            return Task.FromResult(new PageDto<TaskSummaryDto>([MoveSummary("Open")], null, "v1", 1));
        });
        await model.InitializeAsync();
        var column = Assert.Single(model.BoardColumns);
        var card = Assert.Single(column.Cards);
        column.ViewportTaskId = int.Parse(card.Id);
        column.ViewportTaskOffset = 17;
        column.IsViewportRestorePending = false;
        var version = column.ViewportRestoreVersion;
        var initialReads = reads;

        model.PrepareCustomBoardColumnShells();

        Assert.True(column.IsViewportRestorePending);
        Assert.Equal(version + 1, column.ViewportRestoreVersion);
        Assert.Equal(int.Parse(card.Id), column.ViewportTaskId);
        Assert.Equal(17, column.ViewportTaskOffset);
        Assert.Same(column, Assert.Single(model.BoardColumns));
        Assert.Same(card, Assert.Single(column.Cards));
        Assert.Equal(initialReads, reads);
        model.PrepareCustomBoardColumnShells();
        Assert.Equal(version + 1, column.ViewportRestoreVersion);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public async Task ReattachingPagedBoardDoesNotInventMissingTaskViewport(int? anchor)
    {
        var model = PagedBoardModel(taskRead: _ => Task.FromResult(
            new PageDto<TaskSummaryDto>([MoveSummary("Open")], null, "v1", 1)));
        await model.InitializeAsync();
        var column = Assert.Single(model.BoardColumns);
        var card = Assert.Single(column.Cards);
        column.ViewportTaskId = anchor;
        column.ViewportTaskOffset = 17;
        column.IsViewportRestorePending = false;
        var version = column.ViewportRestoreVersion;

        model.PrepareCustomBoardColumnShells();

        Assert.False(column.IsViewportRestorePending);
        Assert.Equal(version, column.ViewportRestoreVersion);
        Assert.Equal(anchor, column.ViewportTaskId);
        Assert.Equal(17, column.ViewportTaskOffset);
        Assert.Same(card, Assert.Single(column.Cards));
    }

    [Fact]
    public async Task OrdinaryPageKeepsCommandsAndAlreadyDisplayedObjects()
    {
        var reads = 0;
        var model = PagedBoardModel(taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>(
            [new(77 + reads++, 7, "Title", "Preview", "Open", 1024, "High", "", false, false,
                null, null, null, null, null, null, null, 0, 0, 0, 0, "None", "", 1, "", null, [])], reads == 1 ? "more" : null, "v1", 123)));
        await model.InitializeAsync();
        var column = Assert.Single(model.BoardColumns);
        var more = column.LoadMoreCommand;
        var previous = column.LoadPreviousCommand;
        var task = Assert.Single(model.Board.Tasks);
        var card = Assert.Single(column.Cards);
        await more!.ExecuteAsync(null);
        Assert.Same(more, column.LoadMoreCommand);
        Assert.Same(previous, column.LoadPreviousCommand);
        Assert.Same(task, model.Board.Tasks[0]);
        Assert.Same(card, column.Cards[0]);
        Assert.Equal(2, column.Cards.Count);
    }

    [Fact]
    public async Task IndependentlyDeserializedUnchangedStepPreviewKeepsDisplayedCardIdentity()
    {
        var payload = System.Text.Json.JsonSerializer.Serialize(MoveSummary("Open") with
        {
            StepCount = 1,
            StepPreview = [new(3, "Unchanged step", false, 0)]
        });
        var summaries = new List<TaskSummaryDto>();
        var model = PagedBoardModel(taskRead: _ =>
        {
            var summary = System.Text.Json.JsonSerializer.Deserialize<TaskSummaryDto>(payload)!;
            summaries.Add(summary);
            return Task.FromResult(new PageDto<TaskSummaryDto>([summary], null, "v1", 1));
        });
        await model.InitializeAsync();
        var column = Assert.Single(model.BoardColumns);
        var card = Assert.Single(column.Cards);
        var task = Assert.Single(model.Board.Tasks);
        var changes = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        column.Cards.CollectionChanged += (_, change) => changes.Add(change.Action);

        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);

        Assert.Equal(2, summaries.Count);
        Assert.NotSame(summaries[0].StepPreview, summaries[1].StepPreview);
        Assert.Equal(summaries[0].StepPreview.ToArray(), summaries[1].StepPreview.ToArray());
        Assert.Equal(payload, System.Text.Json.JsonSerializer.Serialize(summaries[1]));
        Assert.Same(column, Assert.Single(model.BoardColumns));
        Assert.Same(card, Assert.Single(column.Cards));
        Assert.Same(task, Assert.Single(model.Board.Tasks));
        Assert.Empty(changes);
    }

    [Fact]
    public async Task CategoryAndPositionChangeWithIndependentEqualStepPreviewKeepsDisplayedCardIdentity()
    {
        var summary = MoveSummary("Open") with
        {
            StepCount = 1,
            StepPreview = [new(3, "Unchanged step", false, 0)]
        };
        var reads = new List<TaskSummaryDto>();
        var model = PagedBoardModel(taskRead: _ =>
        {
            var row = System.Text.Json.JsonSerializer.Deserialize<TaskSummaryDto>(
                System.Text.Json.JsonSerializer.Serialize(summary))!;
            reads.Add(row);
            return Task.FromResult(new PageDto<TaskSummaryDto>([row], null, "v1", 1));
        });
        await model.InitializeAsync();
        var column = Assert.Single(model.BoardColumns);
        var card = Assert.Single(column.Cards);
        var task = Assert.Single(model.Board.Tasks);
        summary = summary with { Category = "OPEN", PositionKey = 2048 };

        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);

        Assert.Equal(2, reads.Count);
        Assert.NotSame(reads[0].StepPreview, reads[1].StepPreview);
        Assert.Equal(reads[0].StepPreview.ToArray(), reads[1].StepPreview.ToArray());
        Assert.Same(card, Assert.Single(column.Cards));
        Assert.Same(task, Assert.Single(model.Board.Tasks));
        Assert.Equal("OPEN", reads[1].Category);
        Assert.Equal(column.Name, task.Category);
        Assert.Equal(2048, task.PositionKey);
    }

    [Fact]
    public async Task ChangedStepPreviewReplacesCardAndUpdatesDisplayedDetails()
    {
        var summary = MoveSummary("Open") with
        {
            StepCount = 1,
            StepPreview = [new(3, "Original step", false, 0)]
        };
        var model = PagedBoardModel(taskRead: _ => Task.FromResult(new PageDto<TaskSummaryDto>(
            [System.Text.Json.JsonSerializer.Deserialize<TaskSummaryDto>(
                System.Text.Json.JsonSerializer.Serialize(summary))!], null, "v1", 1)));
        await model.InitializeAsync();
        var column = Assert.Single(model.BoardColumns);
        var originalCard = Assert.Single(column.Cards);
        var originalTask = Assert.Single(model.Board.Tasks);
        summary = summary with { StepPreview = [new(3, "Updated step", true, 0)] };

        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);

        var card = Assert.Single(column.Cards);
        var task = Assert.Single(model.Board.Tasks);
        Assert.NotSame(originalCard, card);
        Assert.NotSame(originalTask, task);
        var cardStep = Assert.Single(card.StepPreview);
        var taskStep = Assert.Single(task.Steps);
        Assert.Equal("Updated step", cardStep.Title);
        Assert.True(cardStep.IsComplete);
        Assert.Equal("Updated step", taskStep.Title);
        Assert.True(taskStep.IsComplete);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullBoardReconciliationDoesNotScanEveryRowForEveryUnchangedOrReplacedRow(bool replace)
    {
        const int count = 1500;
        var original = Enumerable.Range(1, count).Select(_ => new EqualityCountedRow()).ToArray();
        var target = new System.Collections.ObjectModel.ObservableCollection<EqualityCountedRow>(original);
        var desired = replace ? Enumerable.Range(1, count).Select(_ => new EqualityCountedRow()).ToArray() : original;
        EqualityCountedRow.EqualityCalls = 0;
        typeof(BoardViewModel).GetMethod("ReconcileRows", BindingFlags.Static | BindingFlags.NonPublic)!
            .MakeGenericMethod(typeof(EqualityCountedRow)).Invoke(null, [target, desired]);
        Assert.True(EqualityCountedRow.EqualityCalls <= count * 4, $"Equality calls: {EqualityCountedRow.EqualityCalls}");
        Assert.Equal(count, target.Count);
        for (var index = 0; index < count; index++) Assert.Same(desired[index], target[index]);
    }

    private sealed class EqualityCountedRow
    {
        public static int EqualityCalls;
        public override bool Equals(object? other) { EqualityCalls++; return ReferenceEquals(this, other); }
        public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
    }

    [Fact]
    public async Task ModernBoardLoadsSummaryWindowWithoutLegacyTaskEnumeration()
    {
        var model = PagedBoardModel();
        await model.InitializeAsync();
        Assert.True(model.UsesTaskPages);
        Assert.Empty(model.LoadErrorMessage);
        var column = Assert.Single(model.BoardColumns);
        Assert.Equal(123, column.TotalCount);
        var card = Assert.Single(column.Cards);
        Assert.Equal("Truncated preview", card.Description);
        Assert.Equal(5, card.StepCount);
        Assert.Equal(2, card.CompletedStepCount);
        Assert.Equal(2, card.HiddenStepCount);
        Assert.Equal(3, card.AttachmentCount);
        Assert.False(Assert.Single(model.Board.Tasks).HasCompleteDetails);
        Assert.Throws<InvalidOperationException>(() => model.Board.Tasks[0].ToTaskDTO());
    }

    [Fact]
    public async Task RefreshDoesNotOverwriteUnsavedTaskDraft()
    {
        var model = PagedBoardModel();
        await model.InitializeAsync();
        model.NewTask("Open");
        var draft = model.CurrentTask;
        draft.Title = "Unsaved text";
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.Same(draft, model.CurrentTask);
        Assert.Equal("Unsaved text", model.CurrentTask.Title);
        Assert.True(model.IsPaneOpen);
    }

    [Fact]
    public async Task RefreshPreservesTaskViewportButStartOfBoardResetsItWithoutLosingDraft()
    {
        var model = PagedBoardModel();
        await model.InitializeAsync();
        var column = Assert.Single(model.BoardColumns);
        column.IsViewportRestorePending = false;
        column.IsViewportAnchor = true;
        column.ViewportTaskId = 77;
        column.ViewportTaskOffset = 18;
        model.NewTask("Open");
        model.CurrentTask.Title = "Keep this draft";
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.Same(column, Assert.Single(model.BoardColumns));
        Assert.True(column.IsViewportRestorePending);
        Assert.Equal(77, column.ViewportTaskId);
        Assert.Equal(18, column.ViewportTaskOffset);
        await model.ShowFirstBoardColumnsCommand.ExecuteAsync(null);
        Assert.True(column.IsViewportRestorePending);
        Assert.Null(column.ViewportTaskId);
        Assert.Equal(0, column.ViewportTaskOffset);
        Assert.Equal("Keep this draft", model.CurrentTask.Title);
        Assert.True(model.IsPaneOpen);
    }

    [Fact]
    public async Task DeniedAnchoredRefreshHidesOldBoardContentWithoutErasingTheDraft()
    {
        var denied = false;
        var model = PagedBoardModel(columnRead: method => denied
            ? throw new KanbanTasker.Api.Client.KanbanApiException(System.Net.HttpStatusCode.NotFound, "Unavailable", "paging_resource_not_found")
            : null);
        await model.InitializeAsync();
        Assert.NotEmpty(model.BoardColumns);
        model.NewTask("Open");
        model.CurrentTask.Title = "Unsubmitted draft";
        denied = true;
        await model.RefreshBoardTaskPagesCommand.ExecuteAsync(null);
        Assert.Empty(model.BoardColumns);
        Assert.Empty(model.Board.Tasks);
        Assert.Empty(model.TaskDetails);
        Assert.Empty(model.Columns);
        Assert.False(model.IsPaneOpen);
        Assert.Equal("Unsubmitted draft", model.CurrentTask.Title);
        Assert.True(model.BoardTaskPages.Catalog.IsAccessDenied);
    }

    [Fact]
    public async Task PagingCanOpenOffPageTaskAndCancelWithoutAddingItToTheVisibleWindow()
    {
        var model = PagedBoardModel();
        await model.InitializeAsync();
        model.RequestOpenTaskAfterLoad(999, notifyWhenUnavailable: true);
        await model.OpenPendingTaskAfterLoadAsync();
        Assert.Equal(999, model.CurrentTask.ID);
        Assert.Equal("Complete details", model.CurrentTask.Description);
        Assert.True(model.CurrentTask.HasCompleteDetails);
        Assert.True(model.IsPaneOpen);
        Assert.DoesNotContain(model.Board.Tasks, task => task.ID == 999);
        model.CancelEdit();
        Assert.False(model.IsPaneOpen);
        Assert.DoesNotContain(model.Board.Tasks, task => task.ID == 999);
    }

    [Fact]
    public void ColumnNeverTreatsAnUnloadedNonemptyServerWindowAsEmpty()
    {
        var column = new KanbanBoardColumn();
        column.UpdatePaging(200, false, true, false, string.Empty);
        Assert.False(column.HasNoCards);
        Assert.Equal("Showing 0 of 200 tasks", column.PagingSummary);
        Assert.Equal(200, column.TotalCount);
    }

    [Fact]
    public async Task ColumnWriteCannotRefreshAReplacementOwner()
    {
        var current = true;
        var pending = new TaskCompletionSource<ColumnMutationResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = PagedBoardModel(method => method.Name == nameof(IClientColumnMutationSession.WriteOwnedColumnAsync)
            ? pending.Task : throw new InvalidOperationException(method.Name), () => current);
        await model.InitializeAsync();
        var writing = model.CreatePagedColumnAsync();
        current = false;
        pending.SetResult(new(new() { Id = 2, BoardId = 7, ColumnName = "New Column" }, "v2"));
        Assert.False(await writing);
        Assert.Single(model.Columns);
        Assert.DoesNotContain(model.Columns, column => column.Id == 2);
    }

    [Fact]
    public async Task ColumnDeletionCannotCloseANewerUnsavedTaskDraft()
    {
        var pending = new TaskCompletionSource<ColumnMutationResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = PagedBoardModel(method => method.Name == nameof(IClientColumnMutationSession.RemoveOwnedColumnAsync)
            ? pending.Task : throw new InvalidOperationException(method.Name));
        await model.InitializeAsync();
        model.NewTask("Open");
        var removing = model.DeletePagedColumnAsync(Assert.Single(model.BoardTaskPages.Catalog.Items), "v1");
        model.NewTask("Open");
        var replacement = model.CurrentTask;
        replacement.Title = "Keep my new draft";
        pending.SetResult(new(null, "v2"));
        Assert.True(await removing);
        Assert.True(model.IsPaneOpen);
        Assert.Same(replacement, model.CurrentTask);
        Assert.Equal("Keep my new draft", model.CurrentTask.Title);
    }

    [Fact]
    public async Task TaskDeletionCannotCommitToAReconfiguredBoardOwner()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = PagedBoardModel(method => method.Name == nameof(IClientBoardTaskSession.DeleteOwnedTaskAsync)
            ? pending.Task : throw new InvalidOperationException(method.Name));
        await model.InitializeAsync();
        await model.EditTaskAsync(77);
        var mutation = typeof(BoardViewModel).GetMethod("MutatePagedTaskAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var removing = (Task)mutation.Invoke(model, [77, true])!;
        var replacementCommits = 0;
        model.ConfigureCloudPaging(CreateProxy<ICompleteBoardPages>(_ => throw new InvalidOperationException("Replacement owner must not be read")),
            22, new(8, 2), () => true, action => { replacementCommits++; action(); });
        pending.SetResult();
        await removing;
        Assert.Equal(0, replacementCommits);
        Assert.True(model.IsPaneOpen);
    }

    [Fact]
    public async Task TaskSaveCannotApplyThroughAReplacementAccountCallback()
    {
        var pending = new TaskCompletionSource<TaskDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = PagedBoardModel(method => method.Name == nameof(IClientBoardTaskSession.SaveOwnedTaskAsync)
            ? pending.Task : throw new InvalidOperationException(method.Name));
        await model.InitializeAsync();
        model.NewTask("Open");
        model.CurrentTask.Title = "Original draft";
        var saving = model.SaveTaskAsync();
        var replacementCommits = 0;
        model.ConfigureCloudPaging(CreateProxy<ICompleteBoardPages>(_ => throw new InvalidOperationException("Replacement owner must not be read")),
            22, new(8, 2), () => true, action => { replacementCommits++; action(); });
        pending.SetResult(new() { Id = 333, BoardId = 7, Title = "Original draft" });
        await saving;
        Assert.Equal(0, replacementCommits);
        Assert.Equal(0, model.CurrentTask.ID);
        Assert.True(model.IsPaneOpen);
    }

    [Fact]
    public async Task QueuedCardMoveCannotDispatchForAReplacementBoardOwner()
    {
        var pending = new TaskCompletionSource<MoveTaskResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = PagedBoardModel(method => method.Name == nameof(IClientBoardTaskSession.MoveOwnedTaskAsync)
            ? pending.Task : throw new InvalidOperationException(method.Name));
        await model.InitializeAsync();
        var mutation = typeof(BoardViewModel).GetMethod("PersistPagedCardMoveAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var request = new KanbanCardMoveRequest { TaskId = 77, SourceColumn = "Open", TargetColumn = "Open" };
        var first = (Task<bool>)mutation.Invoke(model, [request, false, null])!;
        var queued = (Task<bool>)mutation.Invoke(model, [request, false, null])!;
        var replacementCommits = 0;
        model.ConfigureCloudPaging(CreateProxy<ICompleteBoardPages>(_ => throw new InvalidOperationException("Replacement owner must not be read")),
            22, new(8, 2), () => true, action => { replacementCommits++; action(); });
        pending.SetResult(new());
        Assert.False(await first);
        Assert.False(await queued);
        Assert.Equal(0, replacementCommits);
        Assert.Empty(model.LoadErrorMessage);
    }

    [Fact]
    public async Task TaskEditorLoadsChildWindowsAndKeepsDraftWhenMoreRowsArrive()
    {
        var model = PagedBoardModel(childRead: method => method.Name == nameof(IClientTaskChildSession.ReadStepsPageAsync)
            ? Task.FromResult(new PageDto<TaskStepDto>([new() { Id = TestProxy.CurrentArguments![2] is KanbanTasker.Shared.Models.PageRequest { Cursor: null } ? 1 : 2,
                TaskId = 999, Title = "Paged step" }], TestProxy.CurrentArguments![2] is KanbanTasker.Shared.Models.PageRequest { Cursor: null } ? "older" : null, "v1", 2))
            : Task.FromResult(new PageDto<TaskAttachmentDto>([new() { Id = 8, TaskId = 999, FileName = "Page.pdf" }], null, "v1", 1)));
        await model.InitializeAsync();
        await model.EditTaskAsync(999);
        Assert.Single(model.CurrentTaskSteps);
        Assert.Single(model.CurrentTaskAttachments);
        Assert.Equal("Showing 1 of 2 steps", model.StepPageSummary);
        model.CurrentTask.Title = "Unsaved title";
        await model.LoadMoreStepsCommand.ExecuteAsync(null);
        Assert.Equal(2, model.CurrentTaskSteps.Count);
        Assert.Equal("Unsaved title", model.CurrentTask.Title);
        Assert.True(model.IsPaneOpen);
    }

    [Fact]
    public async Task LateChecklistReadCannotPopulateANewerTaskDraft()
    {
        var pending = new TaskCompletionSource<PageDto<TaskStepDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = PagedBoardModel(childRead: method => method.Name == nameof(IClientTaskChildSession.ReadStepsPageAsync)
            ? pending.Task : Task.FromResult(new PageDto<TaskAttachmentDto>([], null, "v1", 0)));
        await model.InitializeAsync();
        var editing = model.EditTaskAsync(999);
        model.NewTask("Open");
        model.CurrentTask.Title = "Keep draft";
        pending.SetResult(new([new() { Id = 8, TaskId = 999, Title = "Old task" }], null, "v1", 1));
        await editing;
        Assert.Equal("Keep draft", model.CurrentTask.Title);
        Assert.Empty(model.CurrentTaskSteps);
    }

    [Fact]
    public async Task ChecklistAppendUsesServerEndAndRetainsNewerInputWhileAwaiting()
    {
        var pending = new TaskCompletionSource<TaskStepAppendResultDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var appended = false;
        var model = PagedBoardModel(mutation: method =>
        {
            Assert.Equal(nameof(IClientTaskChildSession.AppendOwnedStepAsync), method.Name);
            var request = Assert.IsType<TaskStepAppendRequestDto>(TestProxy.CurrentArguments![2]);
            Assert.Equal("Submitted", request.Title);
            Assert.Equal("v1", request.CollectionVersion);
            return pending.Task;
        }, childRead: method => method.Name == nameof(IClientTaskChildSession.ReadStepsPageAsync)
            ? Task.FromResult(new PageDto<TaskStepDto>([new() { Id = 1, TaskId = 999, Title = "Loaded" }], "more", appended ? "v2" : "v1", appended ? 106 : 105))
            : Task.FromResult(new PageDto<TaskAttachmentDto>([], null, "v1", 0)));
        await model.InitializeAsync();
        await model.EditTaskAsync(999);
        model.NewStepTitle = "Submitted";
        var adding = model.AddStepAsync();
        model.NewStepTitle = "Next draft";
        appended = true;
        pending.SetResult(new(new() { Id = 106, TaskId = 999, Position = 105, Title = "Submitted" }, "v2"));
        await adding;
        Assert.Equal("Next draft", model.NewStepTitle);
        Assert.Equal(106, model.StepPages.TotalCount);
        Assert.Single(model.CurrentTaskSteps);
        Assert.False(model.IsStepBusy);
    }

    private static BoardViewModel PagedBoardModel(Func<MethodInfo, object?>? mutation = null, Func<bool>? isOwnerCurrent = null,
        Func<MethodInfo, object?>? childRead = null, Func<MethodInfo, object?>? columnRead = null, TaskMetadataDto? metadata = null,
        Func<MethodInfo, object?>? taskRead = null, Func<MethodInfo, object?>? tagRead = null, bool effective = false)
    {
        object? Read(MethodInfo method) => method.Name switch
        {
            nameof(IClientBoardTaskSession.SupportsBoardTaskPagesAsync) => Task.FromResult(true),
            nameof(IClientBoardTaskSession.ReadEditorConfigurationAsync) => Task.FromResult(new BoardEditorConfiguration(
                [new ColumnDto { Id = 1, BoardId = 7, ColumnName = "Open" }], [])),
            nameof(IClientTaskTagSelectionReader.ReadSelectedTagsAsync) => tagRead?.Invoke(method) ?? Task.FromResult<IReadOnlyList<TaskTagDto>>(
                Assert.IsAssignableFrom<IReadOnlyList<string>>(TestProxy.CurrentArguments![1]).Select((name, index) =>
                    new TaskTagDto { Id = index + 1, WorkspaceId = 11, Name = name }).ToArray()),
            nameof(IClientBoardTaskPageReader.ReadBoardColumnsPageAsync) => columnRead?.Invoke(method) ?? Task.FromResult(new PageDto<BoardColumnSummaryDto>(
                [new(1, 7, "Open", "OPEN", 0, 0, 260, "", false, false, false, 123) { DefaultCategory = "Open" }], null, "v1", 1)),
            nameof(IClientBoardAnchorPageReader.ReadAnchoredBoardColumnsPageAsync) => columnRead?.Invoke(method) ?? Task.FromResult(new PageDto<BoardColumnSummaryDto>(
                [new(1, 7, "Open", "OPEN", 0, 0, 260, "", false, false, false, 123) { DefaultCategory = "Open" }], null, "v1", 1, IsAnchoredWindow: true)),
            nameof(IClientEffectiveBoardPageReader.ReadEffectiveBoardColumnsPageAsync) => columnRead?.Invoke(method)
                ?? throw new InvalidOperationException("An effective header fixture is required."),
            nameof(IClientTaskPageReader.ReadTasksPageAsync) => taskRead?.Invoke(method) ?? Task.FromResult(new PageDto<TaskSummaryDto>(
                [new(77, 7, "Title", "Truncated preview", "Open", 1024, "High", "A,B", false, false,
                    null, null, null, null, null, null, null, 5, 2, 3, 15, "Daily", "RegenerateOnComplete", 2, "Open", null, [])], "more", "v1", 123)),
            nameof(IClientTaskPageReader.ReadTaskMetadataAsync) => Task.FromResult(metadata ?? new TaskMetadataDto
                { Id = (int)TestProxy.CurrentArguments![1]!, BoardId = 7, Category = "Open", Description = "Complete details" }),
            nameof(IClientTaskChildSession.ReadStepsPageAsync) => childRead?.Invoke(method) ?? Task.FromResult(new PageDto<TaskStepDto>([], null, "v1", 0)),
            nameof(IClientTaskChildSession.ReadAttachmentsPageAsync) => childRead?.Invoke(method) ?? Task.FromResult(new PageDto<TaskAttachmentDto>([], null, "v1", 0)),
            nameof(IClientBoardPageReader.ReadActivityPageAsync) => Task.FromResult(new PageDto<TaskActivityEntryDto>([], null, "v1", 0)),
            _ => mutation?.Invoke(method) ?? throw new InvalidOperationException($"Unexpected unbounded read: {method.Name}")
        };
        ICompleteBoardPages reader = effective ? CreateProxy<IEffectiveCompleteBoardPages>(Read) : CreateProxy<ICompleteBoardPages>(Read);
        var model = new BoardViewModel(new PresentationBoard(new BoardDto { Id = 7, WorkspaceId = 11 }),
            CreateProxy<IBoardServices>(), CreateProxy<IBoardReadService>(_ => throw new InvalidOperationException("Legacy board read")),
            CreateProxy<ITaskServices>(), CreateProxy<ITagServices>());
        model.ConfigureCloudPaging(reader, 11, new(7, 1), isOwnerCurrent ?? (() => true), action =>
        {
            if (isOwnerCurrent?.Invoke() == false) throw new OperationCanceledException();
            action();
        });
        return model;
    }

    public interface ICompleteBoardPages : IClientBoardTaskSession, IClientBoardPageReader, IClientColumnMutationSession, IClientTaskChildSession, IClientBoardAnchorPageReader, IClientBoardDestinationSession, IClientTaskTagSelectionReader;
    public interface IEffectiveCompleteBoardPages : ICompleteBoardPages, IClientEffectiveBoardPageReader;
}
