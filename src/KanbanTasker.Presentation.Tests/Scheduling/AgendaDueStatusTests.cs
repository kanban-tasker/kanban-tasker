using KanbanTasker.Presentation.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class AgendaDueStatusTests
{
    [Theory]
    [InlineData(-1441, "Overdue by 1d 0h")]
    [InlineData(-370, "Overdue by 6h 10m")]
    [InlineData(-5, "Overdue by 5m")]
    [InlineData(0, "Due in less than a minute")]
    [InlineData(5, "Due in 5m")]
    [InlineData(370, "Due in 6h 10m")]
    [InlineData(1441, "Due in 1d 0h")]
    public void RelativeLabelsExplainBothDirectionAndDuration(int minutes, string expected)
    {
        var now = new DateTimeOffset(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(expected, AgendaDueStatus.Format(now.AddMinutes(minutes), now, false));
        Assert.Equal("", AgendaDueStatus.Format(now.AddMinutes(minutes), now, true));
        Assert.Equal("", AgendaDueStatus.Format(null, now, false));
    }
}
