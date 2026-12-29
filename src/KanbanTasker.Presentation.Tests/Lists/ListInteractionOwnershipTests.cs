using KanbanTasker.Presentation.Models;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class ListsViewModelTagTests
{
    [Theory]
    [InlineData(2, 1)]
    [InlineData(1, 2)]
    public async Task NavigationRejectsMismatchedDetailBeforeChangingFiltersOrRefreshing(int responseItemId, int responseListId)
    {
        var reader = new ItemReader
        {
            Detail = (_, _) => new TaskListItemDto
            {
                Id = responseItemId,
                ListId = responseListId,
                IsCompleted = true,
                Title = "Unexpected detail"
            }
        };
        using var model = CreatePaged(new(), reader, out _);
        await model.InitializeAsync();
        model.ShowCompleted = false;
        await model.RefreshItemPagesCommand.ExecuteAsync(null);
        var initialReads = reader.Requests.Count;

        Assert.Null(await model.SelectListItemForOpenAsync(1, 1));

        Assert.False(model.ShowCompleted);
        Assert.False(model.IsEditorOpen);
        Assert.Equal(initialReads, reader.Requests.Count);
        Assert.Equal("That list item could not be found.", model.StatusText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AccountReplacementClearsOldListErrorAndStatus(bool failedBeforeQuery)
    {
        var lists = new FakeListServices();
        var reader = new ItemReader();
        using var model = CreatePaged(lists, reader, out var session);
        await model.InitializeAsync();
        var failure = new CloudSessionRefreshUnavailableException("Private old owner detail");
        if (failedBeforeQuery)
        {
            lists.CatalogReadException = failure;
            await model.RefreshAsync();
        }
        else
        {
            reader.Save = _ => throw failure;
            await model.SaveItemAsync(model.ItemPages.Items[0]);
        }
        Assert.Equal("Private old owner detail", model.LoadErrorMessage);
        model.StatusText = "Private old owner status";
        ReplaceListAccount(session);
        Assert.Empty(model.LoadErrorMessage);
        Assert.Empty(model.StatusText);
        Assert.False(model.HasLoadError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StaleTagDialogCannotReplaceNewEditorOrAccountDraft(bool accountChanges)
    {
        using var model = CreatePaged(new(), new(), out var session);
        await model.InitializeAsync();
        var item = model.ItemPages.Items[0];
        model.OpenItemEditor(item);
        var consent = model.CaptureInteractionContext();
        if (accountChanges) ReplaceListAccount(session);
        model.OpenItemEditor(item);
        model.ApplyEditorItemTags(new[] { "New draft tags" });
        Assert.False(model.TryApplyEditorItemTags(consent, [new() { Id = 1, Name = "Old modal selection" }]));
        Assert.Equal("New draft tags", model.EditorItemTags);
    }

    [Fact]
    public async Task CurrentTagDialogAppliesOnlyToItsCapturedEditor()
    {
        using var model = CreatePaged(new(), new(), out _);
        await model.InitializeAsync();
        model.OpenItemEditor(model.ItemPages.Items[0]);
        Assert.True(model.TryApplyEditorItemTags(model.CaptureInteractionContext(), [new() { Id = 1, Name = "Selected tag" }]));
        Assert.Equal("Selected tag", model.EditorItemTags);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StaleArchiveConsentDoesNotExecuteReplacementEditor(bool listEditor)
    {
        var source = new ItemReader();
        using var model = CreatePaged(new(), source, out _);
        await model.InitializeAsync();
        if (listEditor) model.OpenCurrentListEditor();
        else model.OpenItemEditor(model.ItemPages.Items[0]);
        var consent = model.CaptureInteractionContext();
        model.OpenNewItemEditor();
        model.EditorItemTitle = "Replacement draft";
        await model.ArchiveEditorAsync(consent);
        Assert.Equal(0, source.MutationCalls);
        Assert.Equal("Replacement draft", model.EditorItemTitle);
        Assert.True(model.IsEditorOpen);
    }

    [Fact]
    public async Task CurrentArchiveConsentUsesTheApprovedEntityAndOldCardConsentCannotChangeAccount()
    {
        var source = new ItemReader();
        using var model = CreatePaged(new(), source, out var session);
        await model.InitializeAsync();
        model.OpenItemEditor(model.ItemPages.Items[0]);
        await model.ArchiveEditorAsync(model.CaptureInteractionContext());
        Assert.Equal(1, source.MutationCalls);
        var cardConsent = model.CaptureInteractionContext();
        ReplaceListAccount(session);
        Assert.Equal(ListMutationOutcome.OwnershipChanged, await model.ArchiveItemAsync(cardConsent, 1, 1));
        Assert.Equal(1, source.MutationCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NavigationFinalRefreshCannotReturnOldItemAfterAccountOrEditorReplacement(bool accountChanges)
    {
        var source = new ItemReader();
        using var model = CreatePaged(new(new TaskListItemDto { Id = 1, ListId = 1 }), source, out var session);
        await model.InitializeAsync();
        var delayed = new TaskCompletionSource<PageDto<TaskListItemDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Read = (_, _) => delayed.Task;
        var selection = model.SelectListItemForOpenAsync(1, 1);
        if (accountChanges) ReplaceListAccount(session);
        else { model.OpenNewItemEditor(); model.EditorItemTitle = "Latest draft"; }
        delayed.SetResult(new([new() { Id = 1, ListId = 1 }], null, "replacement", 1));
        Assert.Null(await selection);
        if (!accountChanges) Assert.Equal("Latest draft", model.EditorItemTitle);
    }

    [Fact]
    public async Task ReturnedNavigationSelectionCannotOpenAfterAnotherEditorStarts()
    {
        using var model = CreatePaged(new(new TaskListItemDto { Id = 1, ListId = 1 }), new(), out _);
        await model.InitializeAsync();
        var selected = Assert.IsType<ListItemSelection>(await model.SelectListItemForOpenAsync(1, 1));
        model.OpenNewItemEditor();
        model.EditorItemTitle = "Newer draft";
        Assert.False(model.TryOpenItemEditor(selected));
        Assert.Equal("Newer draft", model.EditorItemTitle);
    }

    [Fact]
    public async Task DelayedCatalogSelectionDoesNotCloseAnEditorOpenedAfterItsRequest()
    {
        var reader = new CatalogReader();
        using var model = CreateCatalogModel(new(), reader, out _);
        await model.InitializeAsync();
        var delayed = new TaskCompletionSource<TaskListMetadataDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        reader.Metadata = _ => delayed.Task;
        var selection = model.SelectCatalogListAsync(2);
        model.OpenNewItemEditor();
        model.EditorItemTitle = "Newer draft";
        delayed.SetResult(CatalogReader.Detail(2));
        Assert.False(await selection);
        Assert.Equal(1, model.CurrentList!.Id);
        Assert.Equal("Newer draft", model.EditorItemTitle);
        Assert.True(model.IsEditorOpen);
    }

    private static void ReplaceListAccount(WorkspacesViewModelTests.SessionProxy session)
    {
        session.Id = 99;
        session.Generation++;
        session.Changed?.Invoke(null, new(BackendSessionChangeReason.IdentityChanged));
    }
}
