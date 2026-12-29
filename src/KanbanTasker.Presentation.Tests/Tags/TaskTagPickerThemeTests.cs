using System.Xml.Linq;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class TaskTagPickerThemeTests
{
    [Fact]
    public void LongNamesWrapBesideAnAccessibleCenteredRowAction()
    {
        using var stream = typeof(TaskTagPickerThemeTests).Assembly.GetManifestResourceStream("WinUi.TaskTagPickerDialog.Xaml");
        var markup = XDocument.Load(stream!);
        var list = Assert.Single(markup.Descendants(), element => element.Name.LocalName == "ListView");
        var template = Assert.Single(list.Descendants(), element => element.Name.LocalName == "DataTemplate");
        var row = Assert.Single(template.Elements());
        var checkbox = Assert.Single(row.Elements(), element => element.Name.LocalName == "CheckBox");
        var label = Assert.Single(checkbox.Descendants(), element => element.Name.LocalName == "TextBlock");
        var action = Assert.Single(row.Elements(), element => element.Name.LocalName == "Button");

        Assert.Equal("Disabled", (string?)list.Attribute("ScrollViewer.HorizontalScrollMode"));
        Assert.Equal("Wrap", (string?)label.Attribute("TextWrapping"));
        Assert.Equal("2", (string?)label.Attribute("MaxLines"));
        Assert.Equal("{Binding Tag.Name}", (string?)checkbox.Attribute("AutomationProperties.Name"));
        Assert.Equal("{Binding Tag.Name}", (string?)label.Attribute("ToolTipService.ToolTip"));
        Assert.Equal("1", (string?)action.Attribute("Grid.Column"));
        Assert.Equal("Center", (string?)action.Attribute("VerticalAlignment"));
        Assert.Null(action.Attribute("Visibility"));
    }

    [Fact]
    public void TagSectionUsesThemeFillWithoutADarkOutline()
    {
        using var stream = typeof(TaskTagPickerThemeTests).Assembly.GetManifestResourceStream("WinUi.TaskTagPickerDialog.Xaml");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        var markup = XDocument.Parse(reader.ReadToEnd());
        var section = Assert.Single(markup.Descendants(),
            element => element.Name.LocalName == "Border" && element.Descendants().Any(child => child.Name.LocalName == "ListView"));

        Assert.Equal("0", (string?)section.Attribute("BorderThickness"));
        Assert.Null(section.Attribute("BorderBrush"));
        Assert.Equal("{ThemeResource ControlFillColorSecondaryBrush}", (string?)section.Attribute("Background"));
        Assert.Equal("8", (string?)section.Attribute("CornerRadius"));
    }
}
