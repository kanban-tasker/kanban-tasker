using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class ListsViewModelTagTests
{
    [Fact]
    public async Task AcknowledgedItemCreationSurvivesSearchChangeWithoutDuplicateRetry()
    {
        var pending = new TaskCompletionSource<TaskListItemDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new ItemReader { Save = _ => pending.Task };
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        model.OpenNewItemEditor();
        model.EditorItemTitle = "One new item";
        var save = model.SaveEditorAsync();
        model.SearchQuery = "Different filter";
        model.ShowCompleted = true;
        pending.SetResult(new() { Id = 99, ListId = 1, Title = "One new item" });
        await save;
        await model.SaveEditorAsync();
        Assert.Equal(1, source.MutationCalls);
        Assert.False(model.IsEditorOpen);
        Assert.False(model.HasUncertainMutation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcknowledgedListCreationIgnoresFilterButPreservesReplacementEditor(bool replaceEditor)
    {
        var pending = new TaskCompletionSource<TaskListDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new CatalogReader { Save = _ => pending.Task };
        using var model = CreateCatalogModel(new(), source, out _);
        await model.InitializeAsync();
        model.OpenNewListEditor();
        model.EditorListName = "Original new list";
        var save = model.SaveEditorAsync();
        model.CatalogQuery = "Different catalog filter";
        if (replaceEditor)
        {
            model.OpenNewListEditor();
            model.EditorListName = "Replacement draft";
        }
        pending.SetResult(new() { Id = 99, WorkspaceId = 5, Name = "Original new list" });
        await save;
        Assert.Single(source.Saves);
        Assert.Equal(replaceEditor, model.IsEditorOpen);
        if (replaceEditor) Assert.Equal("Replacement draft", model.EditorListName);
        else
        {
            await model.SaveEditorAsync();
            Assert.Single(source.Saves);
            Assert.Equal(99, model.CurrentList!.Id);
        }
        Assert.False(model.HasUncertainMutation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UncertainLocalListSaveKeepsDraftAndCannotBlindlyResubmit(bool missingAcknowledgment)
    {
        var lists = new FakeListServices
        {
            SaveListOverride = _ => missingAcknowledgment
                ? new(null!) { Success = true }
                : throw new IOException("Committed but acknowledgment was lost.")
        };
        using var model = CreateSubject(lists, new FakeTagCatalogService());
        await model.InitializeAsync();
        model.OpenNewListEditor();
        model.EditorListName = "Keep new-list draft";
        model.EditorListNotes = "Complete unsaved notes";
        await model.SaveEditorAsync();
        await model.SaveEditorAsync();
        Assert.Equal(1, lists.ListSaveCount);
        Assert.True(model.HasUncertainMutation);
        Assert.True(model.IsEditorOpen);
        Assert.Equal("Keep new-list draft", model.EditorListName);
        Assert.Equal("Complete unsaved notes", model.EditorListNotes);
        Assert.False(model.SaveEditorCommand.CanExecute(null));
    }

    [Fact]
    public async Task LocalReorderUsesCapturedScopeForBothReadAndWrite()
    {
        var item = new TaskListItemDto { Id = 1, ListId = 1 };
        var local = new FakeListServices(item, new() { Id = 2, ListId = 1 });
        var router = new FakeListServices { CapturedService = local };
        using var model = CreateSubject(router, new FakeTagCatalogService());
        await model.InitializeAsync();
        var initialReads = local.ItemReadCount;
        await model.MoveItemAsync(item, 1);
        Assert.Equal(1, local.ReorderCount);
        Assert.Equal(initialReads + 2, local.ItemReadCount); // Mutation neighbors and the post-save refresh both use the captured scope.
        Assert.Equal(0, router.ReorderCount);
    }

    [Fact]
    public async Task LostMoveAcknowledgmentRequiresInspectionBeforeAnotherRelativeMove()
    {
        var source = new ItemReader { Move = () => throw new HttpRequestException("lost response") };
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        var item = model.ItemPages.Items[0];
        await model.MoveItemAsync(item, 1);
        await model.MoveItemAsync(item, 1);
        Assert.True(model.HasUncertainMutation);
        Assert.Single(source.Moves);
        Assert.Contains("may have completed", model.StatusText);
        model.AcknowledgeMutationCommand.Execute(null);
        Assert.Single(source.Moves);
    }

    [Fact]
    public async Task UntouchedRepeatedTimeRetainsExactStoredInstantWhileEditedRepeatedTimeKeepsDraft()
    {
        var instant = new DateTimeOffset(2026, 11, 1, 1, 30, 27, TimeSpan.FromHours(-4)).AddTicks(1234);
        var item = new TaskListItemDto { Id = 1, ListId = 1, Title = "Existing", DueAt = instant };
        var lists = new FakeListServices(item);
        using var model = new KanbanTasker.Presentation.ViewModels.ListsViewModel(lists, new FakeBoardServices(),
            new FakeWorkspaceSelectionService(), new FakeTagCatalogService(),
            editorTimeZone: TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"));
        await model.InitializeAsync();
        model.OpenItemEditor(item);
        model.EditorItemTitle = "Title-only edit";
        await model.SaveEditorAsync();
        Assert.Equal(1, lists.SaveCount);
        Assert.Equal(instant, lists.GetItem(1, 1)!.DueAt);
        Assert.Equal(instant.Offset, lists.GetItem(1, 1)!.DueAt!.Value.Offset);
        model.OpenItemEditor(lists.GetItem(1, 1));
        model.EditorItemDueTime = new(1, 45, 0);
        await model.SaveEditorAsync();
        Assert.True(model.IsEditorOpen);
        Assert.Equal(1, lists.SaveCount);
        Assert.Contains("occurs twice", model.StatusText);
        Assert.Equal(new TimeSpan(1, 45, 0), model.EditorItemDueTime);
        model.EditorItemDueTime = new(2, 30, 0);
        await model.SaveEditorAsync();
        Assert.False(model.IsEditorOpen);
        Assert.Equal(2, lists.SaveCount);
        Assert.Equal(TimeSpan.FromHours(-5), lists.GetItem(1, 1)!.DueAt!.Value.Offset);
    }

    [Fact]
    public async Task LocalMutationUsesCapturedServiceRatherThanAmbientRouter()
    {
        var local = new FakeListServices();
        var router = new FakeListServices { CapturedService = local };
        using var model = CreateSubject(router, new FakeTagCatalogService());
        await model.InitializeAsync();
        var result = await model.SaveItemAsync(new() { Id = 1, ListId = 1, Title = "Local draft" });
        Assert.Equal(ListMutationOutcome.Applied, result);
        Assert.Equal(1, local.SaveCount);
        Assert.Equal(0, router.SaveCount);
    }

    [Fact]
    public async Task EditorCannotDispatchIntoAReplacementWorkspace()
    {
        var source = new ItemReader();
        using var model = CreatePaged(new(), source, out var session);
        await model.InitializeAsync();
        model.OpenNewItemEditor();
        model.EditorItemTitle = "Old owner draft";
        // Even without the notification being delivered, the origin must reject the new identity.
        session.Id = 99;
        session.Generation++;
        await model.SaveEditorAsync();
        Assert.Equal(0, source.MutationCalls);
        Assert.Equal("Old owner draft", model.EditorItemTitle);
    }

    [Fact]
    public async Task FailedItemSaveKeepsEditorAndUnsavedText()
    {
        var source = new ItemReader { Save = _ => throw new KanbanApiException(HttpStatusCode.BadRequest, "Invalid title") };
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        model.OpenItemEditor(model.ItemPages.Items[0]);
        model.EditorItemTitle = "Keep this draft";
        await model.SaveEditorAsync();
        Assert.True(model.IsEditorOpen);
        Assert.Equal("Keep this draft", model.EditorItemTitle);
        Assert.False(model.HasUncertainMutation);
        Assert.Equal(1, source.MutationCalls);
    }

    [Fact]
    public async Task LostSaveResponseKeepsDraftAndRequiresExplicitResultCheckBeforeResubmission()
    {
        var source = new ItemReader { Save = _ => throw new HttpRequestException("lost response") };
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        model.OpenItemEditor(model.ItemPages.Items[0]);
        model.EditorItemTitle = "Keep this draft";
        await model.SaveEditorAsync();
        await model.SaveEditorAsync();
        await model.RefreshItemPagesCommand.ExecuteAsync(null);
        Assert.True(model.IsEditorOpen);
        Assert.True(model.HasUncertainMutation);
        Assert.False(model.SaveEditorCommand.CanExecute(null));
        Assert.Equal(1, source.MutationCalls);
        model.AcknowledgeMutationCommand.Execute(null);
        Assert.False(model.HasUncertainMutation);
        Assert.True(model.SaveEditorCommand.CanExecute(null));
        Assert.Equal(1, source.MutationCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OldAccountMutationCannotPublishSuccessOrDenial(bool denied)
    {
        var pending = new TaskCompletionSource<TaskListItemDto>();
        var source = new ItemReader { Save = _ => pending.Task };
        using var model = CreatePaged(new(), source, out var session);
        await model.InitializeAsync();
        var item = model.ItemPages.Items[0];
        var save = model.SaveItemAsync(item);
        session.Id = 99;
        session.Generation++;
        session.Changed?.Invoke(null, new(BackendSessionChangeReason.IdentityChanged));
        var replacementStatus = model.StatusText;
        if (denied) pending.SetException(new KanbanApiException(HttpStatusCode.Forbidden, "old denial"));
        else pending.SetResult(item);
        Assert.Equal(ListMutationOutcome.OwnershipChanged, await save);
        Assert.Equal(replacementStatus, model.StatusText);
        Assert.Empty(model.ItemPages.Items);
        Assert.False(model.HasUncertainMutation);
        Assert.Single(source.Requests);
    }

    [Fact]
    public async Task FailedArchiveDoesNotCloseItemEditor()
    {
        var source = new ItemReader { Save = _ => throw new KanbanApiException(HttpStatusCode.Forbidden, "not allowed") };
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        model.OpenItemEditor(model.ItemPages.Items[0]);
        await model.ArchiveEditorAsync();
        Assert.True(model.IsEditorOpen);
        Assert.False(model.HasUncertainMutation);
    }
}
