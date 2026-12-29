using System.Xml.Linq;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class RecoverableReadPresentationTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Helpers = "using:KanbanTasker.WinUI.Helpers";

    [Fact]
    public void MyPlateHasOneRetryActionInsideItsErrorBannerForBothDataModes()
    {
        var view = ReadView("WinUi.MyPlateView.Xaml");
        var banner = Assert.Single(view.Descendants(Xaml + "Border"),
            element => ((string?)element.Attribute("Visibility"))?.Contains("HasLoadError") == true);
        var retry = Assert.Single(view.Descendants(Xaml + "Button"),
            element => (string?)element.Attribute("Content") == "Try again");

        Assert.Contains(retry, banner.Descendants());
        Assert.Equal("1", (string?)retry.Attribute("Grid.Column"));
        Assert.Equal("{Binding LoadedCommand}", (string?)retry.Attribute("Command"));
        Assert.Single(view.Descendants(Xaml + "TextBlock"),
            element => (string?)element.Attribute("Text") == "{Binding LoadErrorMessage}");
        Assert.DoesNotContain(view.Descendants(), element =>
            (string?)element.Attribute("Text") == "{Binding TaskPages.Error}");
    }

    [Fact]
    public void BoardCatalogUsesBidirectionalScrollCommandsWithoutPagingButtons()
    {
        var view = ReadView("WinUi.BoardsView.Xaml");
        var list = Assert.Single(view.Descendants(Xaml + "ListView"),
            element => element.Attribute(Helpers + "IncrementalScroll.Command") is not null);

        Assert.Equal("{x:Bind ViewModel.LoadMoreBoardsCommand}",
            (string?)list.Attribute(Helpers + "IncrementalScroll.Command"));
        Assert.Equal("{x:Bind ViewModel.LoadPreviousBoardsCommand}",
            (string?)list.Attribute(Helpers + "IncrementalScroll.PreviousCommand"));
        Assert.DoesNotContain(list.Descendants(Xaml + "Button"), element =>
            (string?)element.Attribute("Content") is "More boards" or "Previous boards");
    }

    private static XDocument ReadView(string resource)
    {
        using var stream = typeof(RecoverableReadPresentationTests).Assembly.GetManifestResourceStream(resource);
        Assert.NotNull(stream);
        return XDocument.Load(stream);
    }
}
