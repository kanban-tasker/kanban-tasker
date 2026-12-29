using System.Xml.Linq;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ConfiguredColumnPickerControlTests
{
    [Fact]
    public void ActualConfiguredPopupHasFiniteVirtualizedAccessibleReversibleRows()
    {
        using var source = typeof(ConfiguredColumnPickerControlTests).Assembly.GetManifestResourceStream("WinUi.ConfiguredColumnPicker.Xaml");
        Assert.NotNull(source);
        var view = XDocument.Load(source);
        var rows = Assert.Single(view.Descendants(), element => element.Name.LocalName == "ListView");
        Assert.Null(rows.Attribute("Height"));
        Assert.Equal("240", rows.Attribute("MaxHeight")?.Value);
        Assert.Equal("Matching configured columns", rows.Attribute("AutomationProperties.Name")?.Value);
        Assert.Contains(rows.Descendants(), element => element.Name.LocalName == "ItemsStackPanel");
        Assert.Equal("ColumnRows_ItemClick", rows.Attribute("ItemClick")?.Value);
        foreach (var action in new[] { "Previous_Click", "More_Click", "Refresh_Click" })
        {
            var button = Assert.Single(view.Descendants(), element => element.Attribute("Click")?.Value == action);
            Assert.Equal("44", button.Attribute("MinHeight")?.Value);
        }
        Assert.Contains(view.Descendants(), element => element.Attribute("AutomationProperties.LiveSetting")?.Value == "Polite");
        Assert.Contains(view.Descendants(), element => element.Name.LocalName == "FontIcon"
            && element.Attribute("Glyph")?.Value == "\uE70D");
        Assert.Contains(view.Descendants(), element => element.Name.LocalName == "TextBlock"
            && element.Attribute("TextTrimming")?.Value == "CharacterEllipsis");
    }
}
