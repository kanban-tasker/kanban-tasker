using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class WorkspaceTagsCatalogBindingTests
{
    [Fact]
    public void CatalogUsesNativeBidirectionalScrollWithoutRedundantPagingButtons()
    {
        var source = Read("WinUi.WorkspaceTagsView.Xaml");
        Assert.Contains("helpers:IncrementalScroll.Command=\"{Binding LoadMoreTagsCommand}\"", source);
        Assert.Contains("helpers:IncrementalScroll.PreviousCommand=\"{Binding LoadPreviousTagsCommand}\"", source);
        Assert.Contains("helpers:IncrementalScroll.HasError=\"{Binding HasTagReadError}\"", source);
        Assert.Contains("ItemsSource=\"{Binding VisibleTags}\"", source);
        Assert.Contains("Text=\"{Binding PageCountText}\"", source);
        Assert.Contains("Click=\"RetryButton_Click\"", source);
        Assert.Contains("CanRetryLoad", source);
        Assert.DoesNotContain("Content=\"Load more tags\"", source);
        Assert.DoesNotContain("Content=\"Load previous tags\"", source);
    }

    [Fact]
    public void CatalogRestoresVisibleRowOnlyWhileItsWindowIsCurrent()
    {
        var source = Read("WinUi.WorkspaceTagsViewport.Source");
        Assert.Contains("ReversibleListViewport", source);
        Assert.Contains("ViewModel.CaptureTagAnchor", source);
        Assert.Contains("ViewModel.OwnsTagWindow(generation)", source);
        Assert.Contains("TagViewport.WindowChanged", source);
        Assert.Contains("_tagViewport?.Unloaded()", source);
    }

    private static string Read(string name)
    {
        using var stream = typeof(WorkspaceTagsCatalogBindingTests).Assembly.GetManifestResourceStream(name);
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
