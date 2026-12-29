using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class WorkspaceSwitcherBindingTests
{
    [Fact]
    public void SwitcherUsesBidirectionalScrollInsteadOfManualPagingButtons()
    {
        var markup = Read("WinUi.MainPage.Xaml");
        var source = Read("WinUi.MainPage.Source");

        Assert.DoesNotContain("Content=\"Start of results\"", markup);
        Assert.DoesNotContain("Content=\"Load more workspaces\"", markup);
        Assert.DoesNotContain("Content=\"Previous workspaces\"", markup);
        Assert.Contains("Content=\"Refresh workspaces\"", markup);
        Assert.Contains("IncrementalScroll.SetCommand(WorkspaceSwitcherList, ViewModel.LoadMoreSwitcherWorkspacesCommand)", source);
        Assert.Contains("IncrementalScroll.SetPreviousCommand(WorkspaceSwitcherList, ViewModel.LoadPreviousSwitcherWorkspacesCommand)", source);
        Assert.Contains("IncrementalScroll.SetHasError(WorkspaceSwitcherList, ViewModel.WorkspaceSwitcherPages.HasError)", source);
        Assert.Contains("DiscoveryListViewport.Restore", source);
    }

    private static string Read(string name)
    {
        using var stream = typeof(WorkspaceSwitcherBindingTests).Assembly.GetManifestResourceStream(name);
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
