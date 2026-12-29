using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ScheduleOccurrenceIdentityTests
{
    [Fact]
    public async Task RecurrenceLegacyIdsMayRepeatWithinAndAcrossPagesWithDistinctProjectionOrdinals()
    {
        using var state = new SchedulePageCollection();
        var projection = Guid.NewGuid();
        var reads = 0;
        state.Reset((_, _, _, _) =>
        {
            var rows = ++reads == 1
                ? new[] { Occurrence(101), Occurrence(107) }
                : new[] { Occurrence(113) };
            return Task.FromResult(new SchedulePageReadResult(new(rows,
                reads == 1 ? "next-recurrence" : null, "v1", 3, ProjectionId: projection), null, null));
        }, () => true);

        await state.LoadMoreAsync();
        Assert.False(state.HasError);
        Assert.Equal(new long[] { 101, 107 }, state.Items.Select(item => item.ProjectionOrdinal));

        await state.LoadMoreAsync();
        Assert.False(state.HasError);
        Assert.Equal(new long[] { 101, 107, 113 }, state.Items.Select(item => item.ProjectionOrdinal));
        Assert.All(state.Items, item => Assert.Equal("clipped-recurrence", item.Id));
        Assert.True(state.IsComplete);
        Assert.Equal(2, reads);
    }

    private static ScheduleOccurrenceDto Occurrence(long ordinal) => new()
    {
        Id = "clipped-recurrence",
        ProjectionOrdinal = ordinal
    };
}
