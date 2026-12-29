using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ListItemCardTests
{
    [Fact]
    public void EmptyTags_HasNoVisibleChips()
    {
        var item = new TaskListItemDto { Tags = "  " };

        var subject = new ListItemCard(item);

        Assert.Same(item, subject.Item);
        Assert.False(subject.HasTags);
        Assert.Empty(subject.TagChips);
    }

    [Fact]
    public void Tags_AreTrimmedAndDeduplicatedCaseInsensitively()
    {
        var subject = new ListItemCard(new TaskListItemDto
        {
            Tags = " Design, backend, design, , BACKEND "
        });

        Assert.Equal(["Design", "backend"], subject.TagChips.Select(tag => tag.Name));
    }

    [Fact]
    public void CatalogColors_AreResolvedCaseInsensitively()
    {
        var colors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["design"] = "#22C55E"
        };

        var subject = new ListItemCard(
            new TaskListItemDto { Tags = "Design" },
            colors);

        Assert.Equal("#22C55E", Assert.Single(subject.TagChips).ColorHex);
    }

    [Fact]
    public void UnknownLegacyTag_UsesNeutralFallbackColor()
    {
        var subject = new ListItemCard(
            new TaskListItemDto { Tags = "Legacy" },
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

        Assert.Equal(
            ListItemCard.FallbackTagColorHex,
            Assert.Single(subject.TagChips).ColorHex);
    }

    [Fact]
    public void MoreThanThreeTags_AreSummarizedWithoutLosingTheFullSet()
    {
        var subject = new ListItemCard(new TaskListItemDto
        {
            Tags = "One, Two, Three, Four, Five"
        });

        Assert.Equal(5, subject.TagChips.Count);
        Assert.Equal(2, subject.HiddenTagCount);
        Assert.Equal(["One", "Two", "Three", "+2 more"], subject.DisplayTagChips.Select(tag => tag.Name));
        Assert.Equal("Show 2 more tags", subject.DisplayTagChips[^1].ToolTipText);
        Assert.Equal(ListItemCard.FallbackTagColorHex, subject.DisplayTagChips[^1].ColorHex);
        Assert.True(subject.DisplayTagChips[^1].IsExpansionControl);
    }

    [Fact]
    public void ExpansionControl_ShowsEveryTagAndCanCollapseAgain()
    {
        var subject = new ListItemCard(new TaskListItemDto
        {
            Tags = "One, Two, Three, Four, Five"
        });

        Assert.NotNull(subject.DisplayTagChips[^1].Command);
        subject.DisplayTagChips[^1].Command!.Execute(null);

        Assert.True(subject.AreAllTagsShown);
        Assert.Equal(
            ["One", "Two", "Three", "Four", "Five", "Show less"],
            subject.DisplayTagChips.Select(tag => tag.Name));
        Assert.Equal("Collapse the tag list", subject.DisplayTagChips[^1].ToolTipText);

        Assert.NotNull(subject.DisplayTagChips[^1].Command);
        subject.DisplayTagChips[^1].Command!.Execute(null);

        Assert.False(subject.AreAllTagsShown);
        Assert.Equal(
            ["One", "Two", "Three", "+2 more"],
            subject.DisplayTagChips.Select(tag => tag.Name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("None")]
    [InlineData(" none ")]
    public void MissingDueDateAndRecurrence_HideMetadata(string? recurrenceKind)
    {
        var subject = new ListItemCard(new TaskListItemDto
        {
            DueAt = null,
            RecurrenceKind = recurrenceKind!
        });

        Assert.False(subject.HasDueDate);
        Assert.False(subject.HasRecurrence);
        Assert.False(subject.HasMetadata);
    }

    [Fact]
    public void DueDateWithoutRecurrence_ShowsOnlyDueDateMetadata()
    {
        var subject = new ListItemCard(new TaskListItemDto
        {
            DueAt = new DateTimeOffset(2026, 7, 26, 12, 0, 0, TimeSpan.Zero),
            RecurrenceKind = "None"
        });

        Assert.True(subject.HasDueDate);
        Assert.False(subject.HasRecurrence);
        Assert.True(subject.HasMetadata);
    }

    [Fact]
    public void RecurrenceWithoutDueDate_ShowsOnlyRecurrenceMetadata()
    {
        var subject = new ListItemCard(new TaskListItemDto
        {
            RecurrenceKind = "Weekly"
        });

        Assert.False(subject.HasDueDate);
        Assert.True(subject.HasRecurrence);
        Assert.True(subject.HasMetadata);
    }

    [Fact]
    public void TodayGroup_DueLabelRemainsSelfContained()
    {
        var localDateTime = DateTime.SpecifyKind(DateTime.Today.AddHours(17), DateTimeKind.Unspecified);
        var dueAt = new DateTimeOffset(localDateTime, TimeZoneInfo.Local.GetUtcOffset(localDateTime));

        var subject = new ListItemCard(new TaskListItemDto { DueAt = dueAt }, dueGroupName: "Today");

        Assert.Equal($"Due today · {dueAt:t}", subject.DueLabel);
    }

    [Fact]
    public void ManualOrder_DueLabelIncludesRelativeDateAndTime()
    {
        var localDateTime = DateTime.SpecifyKind(DateTime.Today.AddDays(1).AddHours(17), DateTimeKind.Unspecified);
        var dueAt = new DateTimeOffset(localDateTime, TimeZoneInfo.Local.GetUtcOffset(localDateTime));

        var subject = new ListItemCard(new TaskListItemDto { DueAt = dueAt }, dueGroupName: "Manual order");

        Assert.Equal($"Due tomorrow · {dueAt:t}", subject.DueLabel);
    }

    [Fact]
    public void UpcomingGroup_DueLabelIncludesSpecificDateAndTime()
    {
        var localDateTime = DateTime.SpecifyKind(DateTime.Today.AddDays(5).AddHours(17), DateTimeKind.Unspecified);
        var dueAt = new DateTimeOffset(localDateTime, TimeZoneInfo.Local.GetUtcOffset(localDateTime));

        var subject = new ListItemCard(new TaskListItemDto { DueAt = dueAt }, dueGroupName: "Upcoming");

        Assert.Equal($"Due {dueAt:MMM d} · {dueAt:t}", subject.DueLabel);
    }

    [Fact]
    public void ManualOrder_OverdueItemIsIdentifiedAsPastDue()
    {
        var localDateTime = DateTime.SpecifyKind(DateTime.Today.AddDays(-2).AddHours(17), DateTimeKind.Unspecified);
        var dueAt = new DateTimeOffset(localDateTime, TimeZoneInfo.Local.GetUtcOffset(localDateTime));

        var subject = new ListItemCard(new TaskListItemDto { DueAt = dueAt }, dueGroupName: "Manual order");

        Assert.Equal($"Past due · {dueAt:MMM d} · {dueAt:t}", subject.DueLabel);
    }

    [Fact]
    public void ManualOrder_CompletedItemDoesNotAppearPastDue()
    {
        var localDateTime = DateTime.SpecifyKind(DateTime.Today.AddDays(-2).AddHours(17), DateTimeKind.Unspecified);
        var dueAt = new DateTimeOffset(localDateTime, TimeZoneInfo.Local.GetUtcOffset(localDateTime));

        var subject = new ListItemCard(
            new TaskListItemDto { DueAt = dueAt, IsCompleted = true },
            dueGroupName: "Manual order");

        Assert.Equal($"Due {dueAt:MMM d} · {dueAt:t}", subject.DueLabel);
    }
}
