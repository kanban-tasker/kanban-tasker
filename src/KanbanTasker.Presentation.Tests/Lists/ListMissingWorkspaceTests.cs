using System.Reflection;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class ListsViewModelTagTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CloudListsWithoutSelectedWorkspaceStayRecoverableWithoutLegacyReads(bool pagingSupported)
    {
        var lists = new FakeListServices();
        var reader = new CatalogReader { Supported = pagingSupported, LegacyLists = lists };
        var workspace = new FakeWorkspaceSelectionService();
        workspace.Workspaces.Clear();
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        using var model = new ListsViewModel(lists, new FakeBoardServices(), workspace,
            new FakeTagCatalogService(), reader, session);

        await model.InitializeAsync();
        await model.RefreshAsync();

        Assert.True(model.HasLoadError);
        Assert.Equal("Select or create a cloud workspace, then refresh lists.", model.LoadErrorMessage);
        Assert.False(model.IsLoading);
        Assert.False(model.IsBusy);
        Assert.Null(model.CurrentList);
        Assert.Empty(model.Lists);
        Assert.Empty(reader.Filters);
        Assert.Empty(reader.MetadataReads);
        Assert.Equal(0, lists.CatalogReadCount);
        Assert.Equal(0, lists.ItemReadCount);

        workspace.Workspaces.Add(new WorkspaceDto { Id = 5, Name = "Workspace" });
        await model.RefreshAsync();

        Assert.False(model.HasLoadError);
        Assert.NotNull(model.CurrentList);
        Assert.Equal(pagingSupported, model.UsesCatalogPaging);
    }

    [Fact]
    public async Task CloudWorkspaceRemovalClearsRowsWithoutDiscardingTheUnsavedEditor()
    {
        var lists = new FakeListServices();
        var reader = new CatalogReader { LegacyLists = lists };
        var workspace = new FakeWorkspaceSelectionService();
        var session = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        using var model = new ListsViewModel(lists, new FakeBoardServices(), workspace,
            new FakeTagCatalogService(), reader, session);
        await model.InitializeAsync();
        model.OpenCurrentListEditor();
        model.EditorListNotes = "Unsaved draft must remain recoverable";
        var reads = reader.Filters.Count;

        workspace.Workspaces.Clear();
        await model.RefreshAsync();

        Assert.True(model.HasLoadError);
        Assert.Null(model.CurrentList);
        Assert.Empty(model.Lists);
        Assert.Empty(model.CatalogPages.Items);
        Assert.Empty(model.ItemPages.Items);
        Assert.Equal(reads, reader.Filters.Count);
        Assert.True(model.IsEditorOpen);
        Assert.Equal("Unsaved draft must remain recoverable", model.EditorListNotes);
    }
}
