using System.Xml.Linq;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class HomeStatusPresentationTests
{
    [Fact]
    public void TodayHasOneErrorRecoveryActionAndLoadingOnlyFooter()
    {
        using var stream = typeof(HomeStatusPresentationTests).Assembly
            .GetManifestResourceStream("WinUi.HomeView.Xaml");
        Assert.NotNull(stream);
        var document = XDocument.Load(stream);
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        var selector = Assert.Single(document.Descendants(), element => element.Name.LocalName == "AgendaDisplaySelector");
        var refresh = selector.ElementsAfterSelf().First();
        Assert.Equal(presentation + "Button", refresh.Name);
        Assert.Equal("Refresh Today", (string?)refresh.Attribute("AutomationProperties.Name"));
        Assert.Equal("Refresh Today", (string?)refresh.Attribute("ToolTipService.ToolTip"));
        Assert.Equal("{Binding RefreshAgendaCommand}", (string?)refresh.Attribute("Command"));
        Assert.Equal("{Binding RefreshAgendaCommand.IsRunning}",
            (string?)Assert.Single(refresh.Descendants(presentation + "ProgressRing")).Attribute("IsActive"));

        var retry = Assert.Single(document.Descendants(presentation + "Button"),
            button => (string?)button.Attribute("Content") == "Try again");
        Assert.Equal("{Binding RefreshAgendaCommand}", (string?)retry.Attribute("Command"));
        var errorBanner = Assert.Single(retry.Ancestors(presentation + "Border"));
        Assert.Contains("HasLoadError", (string?)errorBanner.Attribute("Visibility"));

        var footer = Assert.Single(document.Descendants(presentation + "ListView.Footer"));
        var status = Assert.Single(footer.Elements(presentation + "StackPanel"));
        Assert.Contains("TodayPages.IsLoading", (string?)status.Attribute("Visibility"));
        Assert.Empty(footer.Descendants(presentation + "Button"));
        Assert.Empty(footer.Descendants(presentation + "TextBlock"));
        Assert.Equal("{Binding TodayPages.IsLoading}",
            (string?)Assert.Single(footer.Descendants(presentation + "ProgressRing")).Attribute("IsActive"));
    }
}
