using System.Xml.Linq;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class SchedulerLayoutBindingTests
{
    [Fact]
    public void FiltersStayBelowTitleAndSearchDoesNotStretchWithLoadingStatus()
    {
        var markup = XDocument.Parse(Read("WinUi.TaskSchedulerView.Xaml"));
        var search = Assert.Single(markup.Descendants(),
            element => element.Name.LocalName == "TextBox" && (string?)element.Attribute("Header") == "Search");
        var filterRow = Assert.Single(search.Ancestors(),
            element => element.Name.LocalName == "StackPanel" && (string?)element.Attribute("Grid.Row") == "1");

        Assert.Equal("Top", (string?)search.Attribute("VerticalAlignment"));
        Assert.DoesNotContain(filterRow.Descendants(),
            element => (string?)element.Attribute("Text") == "Scheduler");

        var title = Assert.Single(markup.Descendants(),
            element => (string?)element.Attribute("Text") == "Scheduler");
        Assert.Equal("Left", (string?)title.Parent?.Attribute("HorizontalAlignment"));
    }

    [Fact]
    public void ActivityStaysInsideCalendarAndNeverChangesFilterLayout()
    {
        var markup = XDocument.Parse(Read("WinUi.TaskSchedulerView.Xaml"));
        var ring = Assert.Single(markup.Descendants(), element => element.Name.LocalName == "ProgressRing");
        var overlay = Assert.Single(ring.Ancestors(),
            element => element.Name.LocalName == "Border" && (string?)element.Attribute("IsHitTestVisible") == "False");
        var calendar = Assert.Single(overlay.Ancestors(),
            element => element.Name.LocalName == "Border" && (string?)element.Attribute("Grid.Row") == "2");

        Assert.Equal("{Binding IsBusy, Converter={StaticResource BoolToVisibility}}", (string?)overlay.Attribute("Visibility"));
        Assert.Equal("{Binding IsBusy}", (string?)ring.Attribute("IsActive"));
        Assert.Contains(overlay.Descendants(),
            element => (string?)element.Attribute("Text") == "{Binding SchedulerActivityMessage}");
        Assert.DoesNotContain(calendar.Ancestors().First().Descendants(),
            element => (string?)element.Attribute("Text") == "{Binding SchedulePages.Completeness}");
    }

    [Fact]
    public void CalendarHasRefreshForErrorsButNoManualPageNavigation()
    {
        var markup = XDocument.Parse(Read("WinUi.TaskSchedulerView.Xaml"));
        var commands = markup.Descendants()
            .Where(element => element.Name.LocalName == "Button")
            .Select(element => (string?)element.Attribute("Command"))
            .ToArray();

        Assert.Contains("{Binding RefreshCommand}", commands);
        Assert.DoesNotContain("{Binding LoadEarlierScheduleCommand}", commands);
        Assert.DoesNotContain("{Binding LoadMoreScheduleCommand}", commands);
        Assert.DoesNotContain("{Binding LoadScheduleBeginningCommand}", commands);
    }

    [Fact]
    public void MonthButtonCarriesItsCivilDayAndResolvesTheSlotOnActivation()
    {
        var source = Read("WinUi.KanbanSchedulerControl.Source");
        Assert.Contains("Tag = day.DayNumber", source);
        Assert.Contains("ScheduleVisibleRange.StartOfDay(date, TimeZoneInfo.Local)", source);
        Assert.Contains("EmptySlotInvokedCommand.Execute(slot)", source);
    }

    [Fact]
    public void TodayHeaderUsesTheSameBorderGeometryAsOtherDays()
    {
        var source = Read("WinUi.KanbanSchedulerControl.Source");
        var start = source.IndexOf("private FrameworkElement BuildDayHeader", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("\n    private ", start + 1, StringComparison.Ordinal);
        var header = end >= 0 ? source[start..end] : source[start..];

        Assert.Contains("BorderThickness = new Thickness(0, 0, 1, 1)", header);
        Assert.DoesNotContain("BorderThickness = IsToday", header);
        Assert.Contains("Background = IsToday(day) ? TodayTintBrush() : null", header);
    }

    private static string Read(string name)
    {
        using var stream = typeof(SchedulerLayoutBindingTests).Assembly.GetManifestResourceStream(name);
        Assert.NotNull(stream);

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
