using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CalendarSeekUsesOpaqueLongIdentityOnExistingCollectionRoute(bool earlier)
    {
        var projection = Guid.NewGuid();
        var reads = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100,
                    ["schedule", "schedule-occurrence-ordinals", "schedule-occurrence-anchors", "schedule-occurrence-before-anchors"]));
            reads++;
            Assert.EndsWith("/agenda/schedule", request.RequestUri.AbsolutePath);
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            Assert.Equal("50", query["pageSize"]);
            Assert.Equal(projection.ToString("D"), query["projectionId"]);
            Assert.Equal("calendar/v1", query["collectionVersion"]);
            Assert.Equal("8000000000", query[earlier ? "beforeOccurrenceOrdinal" : "anchorOccurrenceOrdinal"]);
            Assert.Null(query[earlier ? "anchorOccurrenceOrdinal" : "beforeOccurrenceOrdinal"]);
            return Json(new PageDto<ScheduleOccurrenceDto>([], null, "calendar/v1", 0, ProjectionId: projection));
        });
        var seek = earlier
            ? new ScheduleOccurrenceSeekQuery { BeforeOccurrenceOrdinal = 8_000_000_000L, CollectionVersion = "calendar/v1" }
            : new ScheduleOccurrenceSeekQuery { AnchorOccurrenceOrdinal = 8_000_000_000L, CollectionVersion = "calendar/v1" };

        await CreateAgenda(transport).ReadSchedulePageAsync(new(), new() { PageSize = 50 }, projection,
            default, new(7, 1), seek);

        Assert.Equal(1, reads);
    }

    [Theory]
    [InlineData("schedule")]
    [InlineData("schedule-occurrence-ordinals")]
    [InlineData("schedule-occurrence-before-anchors")]
    public async Task MissingCalendarSeekCapabilityRejectsBeforeReading(string missing)
    {
        var calls = 0;
        using var transport = new Handler(request =>
        {
            calls++;
            Assert.EndsWith("capabilities", request.RequestUri!.AbsolutePath);
            var capabilities = new[] { "schedule", "schedule-occurrence-ordinals", "schedule-occurrence-before-anchors" };
            return Json(new PagingCapabilitiesDto(1, 50, 100, capabilities.Where(item => item != missing).ToArray()));
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateAgenda(transport).ReadSchedulePageAsync(
            new(), new(), Guid.NewGuid(), default, new(7, 1), new() { BeforeOccurrenceOrdinal = 8_000_000_000L }));

        Assert.Equal(1, calls);
    }
}
