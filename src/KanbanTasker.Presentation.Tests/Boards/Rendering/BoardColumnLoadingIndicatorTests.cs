using System.Xml.Linq;
using KanbanTasker.WinUI.Helpers;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoardColumnLoadingIndicatorTests
{
    [Fact]
    public void FastPageNeverShowsLoadingButHeldPageDoes()
    {
        var start = DateTimeOffset.UnixEpoch;
        var indicator = new DelayedLoadingIndicator();
        indicator.SetLoading(true, start);
        Assert.False(indicator.IsVisible(start.AddMilliseconds(249)));
        indicator.SetLoading(false, start.AddMilliseconds(249));
        Assert.False(indicator.IsVisible(start.AddSeconds(1)));
        indicator.SetLoading(true, start.AddSeconds(2));
        Assert.True(indicator.IsVisible(start.AddSeconds(2).Add(DelayedLoadingIndicator.Delay)));
    }

    [Fact]
    public void FreshInputAndUnloadedOrReplacedOwnerCancelOldIndicator()
    {
        var start = DateTimeOffset.UnixEpoch;
        var indicator = new DelayedLoadingIndicator();
        indicator.SetLoading(true, start);
        indicator.Cancel();
        Assert.False(indicator.IsVisible(start.AddSeconds(2)));
        indicator.SetLoading(true, start.AddSeconds(2));
        Assert.False(indicator.IsVisible(start.AddSeconds(2).AddMilliseconds(249)));
        indicator.Cancel();
        Assert.False(indicator.IsVisible(start.AddSeconds(20)));
    }

    [Fact]
    public void LoadingUsesTheHeaderSummaryWithoutCoveringCardsAndRecoveryKeepsItsOwnRow()
    {
        using var source = typeof(BoardColumnLoadingIndicatorTests).Assembly
            .GetManifestResourceStream("WinUi.KanbanColumnControl.Xaml");
        Assert.NotNull(source);
        var xml = XDocument.Load(source);
        XNamespace names = "http://schemas.microsoft.com/winfx/2006/xaml";
        var host = Assert.Single(xml.Descendants(), element => (string?)element.Attribute(names + "Name") == "CardsHost");
        var rows = host.Elements().Single(element => element.Name.LocalName == "Grid.RowDefinitions").Elements().ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Equal("*", (string?)rows[0].Attribute("Height"));
        Assert.Equal("Auto", (string?)rows[1].Attribute("Height"));
        var indicator = Assert.Single(xml.Descendants(), element => (string?)element.Attribute(names + "Name") == "ColumnLoadingIndicator");
        Assert.Equal("Collapsed", (string?)indicator.Attribute("Visibility"));
        Assert.Equal("False", (string?)indicator.Attribute("IsHitTestVisible"));
        Assert.DoesNotContain(host, indicator.Ancestors());
        var status = indicator.Parent!;
        Assert.Equal("ColumnLoadingStatus", (string?)status.Attribute(names + "Name"));
        Assert.Contains(status.Elements(), element => (string?)element.Attribute("Text") == "Updating cards…");
        var summary = Assert.Single(xml.Descendants(), element => (string?)element.Attribute(names + "Name") == "ColumnCountSummary");
        Assert.Same(summary.Parent, status.Parent);
        Assert.Equal("16", (string?)status.Parent!.Attribute("MinHeight"));
        var error = Assert.Single(host.Elements(), element => (string?)element.Attribute(names + "Name") == "ColumnPagingRecovery");
        Assert.Contains("HasVisiblePagingError", (string?)error.Attribute("Visibility"));
        Assert.Equal("1", (string?)error.Attribute("Grid.Row"));
        Assert.Equal("{ThemeResource SolidBackgroundFillColorBaseBrush}", (string?)error.Attribute("Background"));
        var retry = Assert.Single(error.Descendants(), element => element.Name.LocalName == "Button");
        Assert.Equal("Retry", (string?)retry.Attribute("Content"));
        Assert.Contains("Column.RefreshCommand", (string?)retry.Attribute("Command"));
    }
}
