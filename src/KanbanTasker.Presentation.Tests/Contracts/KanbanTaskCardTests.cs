using KanbanTasker.Presentation.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class KanbanTaskCardTests
{
    [Theory]
    [InlineData("", false)]
    [InlineData(" ", false)]
    [InlineData("None", false)]
    [InlineData("none", false)]
    [InlineData("Unknown", false)]
    [InlineData("Low", true)]
    [InlineData("Medium", true)]
    [InlineData("High", true)]
    [InlineData("Critical", true)]
    public void PriorityBadgeMatchesReactRecognizedPriorityPolicy(string priority, bool visible)
    {
        var card = new KanbanTaskCard { IndicatorColorKey = priority };

        Assert.Equal(visible, card.HasPriority);
    }

    [Fact]
    public void ChangingPriorityNotifiesBadgeLabelAndSortOrder()
    {
        var card = new KanbanTaskCard { IndicatorColorKey = "None" };
        var changed = new List<string?>();
        card.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        card.IndicatorColorKey = "High";

        Assert.True(card.HasPriority);
        Assert.Equal("High", card.PriorityLabel);
        Assert.Contains(nameof(card.HasPriority), changed);
        Assert.Contains(nameof(card.PriorityLabel), changed);
        Assert.Contains(nameof(card.PrioritySortRank), changed);

        card.IndicatorColorKey = "None";

        Assert.False(card.HasPriority);
    }

    [Fact]
    public void EmptyOptionalContent_CollapsesEveryOptionalSection()
    {
        var card = new KanbanTaskCard
        {
            Description = "   ",
            StepPreview = [],
            TagChips = [],
            StepCount = 0,
            HiddenStepCount = 0,
            DueAt = null
        };

        Assert.False(card.HasDescription);
        Assert.False(card.HasStepPreview);
        Assert.False(card.HasHiddenSteps);
        Assert.False(card.HasTags);
        Assert.False(card.HasDueDate);
        Assert.False(card.HasStepSummary);
        Assert.False(card.HasFooter);
    }

    [Fact]
    public void PopulatedOptionalContent_ShowsEveryOptionalSection()
    {
        var card = new KanbanTaskCard
        {
            Description = "Card details",
            StepPreview =
            [
                new KanbanStepPreview { Id = 1, TaskId = 7, Title = "First step" }
            ],
            TagChips =
            [
                new KanbanTagChip { Name = "Planning" }
            ],
            StepCount = 4,
            HiddenStepCount = 1,
            DueAt = new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero)
        };

        Assert.True(card.HasDescription);
        Assert.True(card.HasStepPreview);
        Assert.True(card.HasHiddenSteps);
        Assert.True(card.HasTags);
        Assert.True(card.HasDueDate);
        Assert.True(card.HasStepSummary);
        Assert.True(card.HasFooter);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Footer_IsShownForEitherDueDateOrStepSummary(bool hasDueDate, bool hasSteps)
    {
        var card = new KanbanTaskCard
        {
            DueAt = hasDueDate
                ? new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero)
                : null,
            StepCount = hasSteps ? 1 : 0
        };

        Assert.Equal(hasDueDate, card.HasDueDate);
        Assert.Equal(hasSteps, card.HasStepSummary);
        Assert.True(card.HasFooter);
    }

    [Fact]
    public void HiddenStepSummary_IsReportedAlongsideTheVisiblePreview()
    {
        var card = new KanbanTaskCard
        {
            StepCount = 4,
            HiddenStepCount = 1,
            StepPreview =
            [
                new KanbanStepPreview { Id = 1, TaskId = 7, Title = "First step" }
            ]
        };

        Assert.True(card.HasStepPreview);
        Assert.True(card.HasHiddenSteps);
        Assert.True(card.HasStepSummary);
    }
}
