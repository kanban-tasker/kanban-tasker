using System.Xml.Linq;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class QuickTaskDialogPresentationTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void DialogUsesEstablishedRoundedCorners()
    {
        var dialog = ReadDialog();
        Assert.Equal("12", (string?)dialog.Root?.Attribute("CornerRadius"));
    }

    [Fact]
    public void BoardChoicesFitTheirContentWithinTheFiniteVirtualizedViewport()
    {
        var rows = NamedElement(ReadDialog(), "QuickBoardRows");
        Assert.Null(rows.Attribute("Height"));
        Assert.Equal("240", rows.Attribute("MaxHeight")?.Value);
        Assert.Equal("None", rows.Attribute("SelectionMode")?.Value);
        Assert.Equal("Matching boards", rows.Attribute("AutomationProperties.Name")?.Value);
        Assert.Contains(rows.Descendants(), element => element.Name.LocalName == "ItemsStackPanel");
        Assert.Equal("{x:Bind ViewModel.LoadMoreQuickBoardsCommand}", rows.Attribute("{using:KanbanTasker.WinUI.Helpers}IncrementalScroll.Command")?.Value);
        Assert.Equal("{x:Bind ViewModel.LoadPreviousQuickBoardsCommand}", rows.Attribute("{using:KanbanTasker.WinUI.Helpers}IncrementalScroll.PreviousCommand")?.Value);
    }

    [Theory]
    [InlineData("Earlier boards", "HasEarlierResults", "LoadPreviousQuickBoardsCommand")]
    [InlineData("More boards", "HasMore", "LoadMoreQuickBoardsCommand")]
    public void BoardPagingActionsAreOnlyShownWhenThatDirectionExists(string caption, string state, string command)
    {
        var button = Assert.Single(ReadDialog().Descendants(), element => element.Attribute("Content")?.Value == caption);
        Assert.Equal($"{{x:Bind ViewModel.QuickBoardPages.{state}, Mode=OneWay, Converter={{StaticResource BoolToVisibility}}}}",
            button.Attribute("Visibility")?.Value);
        Assert.Equal($"{{x:Bind ViewModel.{command}}}", button.Attribute("Command")?.Value);
        Assert.Equal("44", button.Attribute("MinHeight")?.Value);
    }

    [Fact]
    public void EmptyErrorMessagesDoNotReserveFormOrFlyoutSpace()
    {
        var errors = ReadDialog().Descendants().Where(element => element.Name.LocalName == "TextBlock"
            && element.Attribute("Text")?.Value is "{x:Bind ViewModel.QuickBoardError, Mode=OneWay}"
                or "{x:Bind ViewModel.QuickColumnPicker.Error, Mode=OneWay}").ToArray();
        Assert.Equal(3, errors.Length);
        Assert.All(errors, error => Assert.Contains("Converter={StaticResource TextToVisibility}", error.Attribute("Visibility")?.Value));
    }

    [Fact]
    public void BoardSelectorShowsADisclosureWithoutReplacingItsContent()
    {
        var dialog = ReadDialog();
        var label = NamedElement(dialog, "BoardSelectionLabel");
        Assert.Equal("CharacterEllipsis", label.Attribute("TextTrimming")?.Value);
        Assert.Contains(NamedElement(dialog, "BoardSelectionButton").Descendants(),
            element => element.Name.LocalName == "FontIcon" && element.Attribute("Glyph")?.Value == "\uE70D");

        using var source = typeof(QuickTaskDialogPresentationTests).Assembly.GetManifestResourceStream("WinUi.QuickTaskDialog.Source");
        Assert.NotNull(source);
        using var reader = new StreamReader(source);
        var code = reader.ReadToEnd();
        Assert.Contains("BoardSelectionLabel.Text = ViewModel.SelectedQuickBoard?.Name", code);
        Assert.DoesNotContain("BoardSelectionButton.Content =", code);
    }

    [Fact]
    public void HiddenLocalPickerCannotWriteBackHostedSelection()
    {
        var dialog = ReadDialog();
        var localPicker = Assert.Single(dialog.Descendants(),
            element => (string?)element.Attribute(Xaml + "Name") == "ColumnPicker");
        Assert.Equal("{x:Bind ViewModel.QuickColumnPicker.SelectedName, Mode=OneWay}",
            (string?)localPicker.Attribute("SelectedItem"));
        Assert.Equal("ColumnPicker_SelectionChanged", (string?)localPicker.Attribute("SelectionChanged"));

        using var source = typeof(QuickTaskDialogPresentationTests).Assembly
            .GetManifestResourceStream("WinUi.QuickTaskDialog.Source");
        Assert.NotNull(source);
        using var reader = new StreamReader(source);
        var code = reader.ReadToEnd();
        var handlerStart = code.IndexOf("private void ColumnPicker_SelectionChanged", StringComparison.Ordinal);
        Assert.True(handlerStart >= 0);
        var handlerEnd = code.IndexOf("private async Task RefreshColumnsAsync", handlerStart, StringComparison.Ordinal);
        Assert.True(handlerEnd > handlerStart);
        var handler = code[handlerStart..handlerEnd];
        Assert.Contains("if (_closed || ViewModel.UsesAgendaPaging) return;", handler);
        Assert.Contains("ViewModel.QuickColumnPicker.SelectedName = ColumnPicker.SelectedItem as string;", handler);
        Assert.DoesNotContain("await ", handler);
        Assert.DoesNotContain("Refresh", handler);

        var hostedPicker = Assert.Single(dialog.Descendants(),
            element => (string?)element.Attribute(Xaml + "Name") == "CloudColumnPicker");
        Assert.Equal("{x:Bind ViewModel.QuickColumnPicker.SelectedName, Mode=TwoWay}",
            (string?)hostedPicker.Attribute("SelectedName"));
    }

    [Fact]
    public void LocalColumnSelectionIsSynchronizedAfterPublishedNamesAndCurrentLoadGuard()
    {
        using var source = typeof(QuickTaskDialogPresentationTests).Assembly
            .GetManifestResourceStream("WinUi.QuickTaskDialog.Source");
        Assert.NotNull(source);
        using var reader = new StreamReader(source);
        var code = reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = code.IndexOf("private async Task RefreshColumnsAsync", StringComparison.Ordinal);
        var end = code.IndexOf("private async void Dialog_PrimaryButtonClick", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var refresh = code[start..end];
        Assert.Contains("await ViewModel.RefreshQuickColumnsAsync(board, query);\n" +
            "            if (_closed || version != _columnLoadVersion) return;\n" +
            "            if (!ViewModel.UsesAgendaPaging)\n" +
            "                ColumnPicker.SelectedItem = ViewModel.QuickColumnPicker.SelectedName;", refresh);
        Assert.DoesNotContain("SelectedIndex =", refresh);
        Assert.DoesNotContain("QuickColumnPicker.SelectedName =", refresh);
        Assert.DoesNotContain("CloudColumnPicker.SelectedName =", refresh);
    }

    private static XDocument ReadDialog()
    {
        using var source = typeof(QuickTaskDialogPresentationTests).Assembly
            .GetManifestResourceStream("WinUi.QuickTaskDialog.Xaml");
        Assert.NotNull(source);
        return XDocument.Load(source);
    }

    private static XElement NamedElement(XDocument document, string name) => Assert.Single(document.Descendants(),
        element => element.Attribute(Xaml + "Name")?.Value == name);
}
