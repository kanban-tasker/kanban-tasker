using System.Net;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.Agenda;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task SelectedCalendarDayUsesCivilDatesAndPreservesOwnerAndSeeks(bool anchor, bool before)
    {
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100,
                    ["calendar-days", "calendar-day-anchors", "calendar-day-before-anchors"]));
            Assert.EndsWith("/agenda/calendar/days/2026-03-08/tasks", request.RequestUri.AbsolutePath);
            var values = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            Assert.Equal("11", values["workspaceId"]);
            Assert.Equal("2026-03-08", values["fromDate"]);
            Assert.Equal("2026-03-09", values["toDate"]);
            Assert.Equal("CivilDueDate", values["dayBasis"]);
            Assert.Equal("America/Detroit", values["timeZoneId"]);
            Assert.Equal("raw-due", values["sort"]);
            Assert.Equal("50", values["pageSize"]);
            Assert.Equal("opaque", values["cursor"]);
            Assert.Equal(anchor ? "12" : null, values["anchorTaskId"]);
            Assert.Equal(before ? "13" : null, values["beforeTaskId"]);
            return Json(new PageDto<AgendaTaskDto>([new() { Id = 77 }], "next", "v1", 201));
        });
        var query = new AgendaQuery
        {
            WorkspaceId = 11, TimeZoneId = "America/Detroit",
            From = DateTimeOffset.Parse("2026-03-08T00:00:00-05:00"),
            To = DateTimeOffset.Parse("2026-03-09T00:00:00-04:00"),
            AnchorTaskId = anchor ? 12 : null, BeforeTaskId = before ? 13 : null
        };
        var result = await CreateAgenda(transport).ReadTasksPageAsync("calendar", query,
            new() { PageSize = 50, Cursor = "opaque" }, default, new(7, 1));
        Assert.Equal(77, Assert.Single(result.Items).Id);
        Assert.Equal(201, result.TotalCount);
        Assert.Equal("next", result.NextCursor);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task CalendarKeepsLegacyFiltersAndRejectsUnsupportedDaySeek(bool modern, bool filtered)
    {
        using var transport = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, modern
                    ? ["agenda-tasks", "agenda-task-anchors", "calendar-days"] : ["agenda-tasks", "agenda-task-anchors"]));
            Assert.EndsWith("/agenda/calendar/tasks", request.RequestUri.AbsolutePath);
            Assert.Contains("anchorTaskId=12", request.RequestUri.Query);
            if (filtered) Assert.Contains("boardId=23", request.RequestUri.Query);
            return Json(new PageDto<AgendaTaskDto>([], null, "v1", 0));
        });
        var read = () => CreateAgenda(transport).ReadTasksPageAsync("calendar", new()
        {
            WorkspaceId = 11, TimeZoneId = "UTC", AnchorTaskId = 12, BoardId = filtered ? 23 : null,
            From = DateTimeOffset.UnixEpoch, To = DateTimeOffset.UnixEpoch.AddDays(1)
        }, new(), default, new(7, 1));
        if (modern && !filtered) await Assert.ThrowsAsync<InvalidOperationException>(read);
        else Assert.Empty((await read()).Items);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AgendaWorkspaceScopePreservesHomeContextAndTaskOrdering(bool summaryRead)
    {
        var asOf = new DateTimeOffset(2026, 10, 2, 12, 30, 0, TimeSpan.FromHours(-4));
        var query = new AgendaQuery
        {
            WorkspaceId = 11, TodayMode = AgendaTodayMode.Home, AsOf = asOf,
            TimeZoneId = "America/New_York", CollectionVersion = "home/v1", Order = AgendaTaskOrder.DuePriority
        };
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, ["agenda-tasks", "agenda-summary"]));
            var values = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            Assert.Equal("11", values["workspaceId"]);
            Assert.Equal("home", values["todayMode"]);
            Assert.Equal(asOf, DateTimeOffset.Parse(values["asOf"]!));
            Assert.Equal(query.TimeZoneId, values["timeZoneId"]);
            Assert.Equal(query.CollectionVersion, values["collectionVersion"]);
            if (summaryRead) return Json(new TodaySummaryDto([], [], [], 0, 0, "home/v1"));
            Assert.Equal("duePriority", values["order"]);
            return Json(new PageDto<AgendaTaskDto>([], null, "home/v1", 0));
        });
        var agenda = CreateAgenda(transport);
        if (summaryRead) await agenda.ReadTodaySummaryAsync(query, default, new(7, 1));
        else await agenda.ReadTasksPageAsync("today-due", query, new(), default, new(7, 1));
        Assert.Equal(asOf, query.AsOf);
        Assert.Equal(11, query.WorkspaceId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AgendaBackwardSeekPreservesAnchorAndRequiresCapability(bool supported)
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, supported
                    ? ["agenda-tasks", "agenda-task-before-anchors"] : ["agenda-tasks"]));
            reads++;
            Assert.Contains("beforeTaskId=77", request.RequestUri.Query);
            Assert.Contains("cursor=prior", request.RequestUri.Query);
            return Json(new PageDto<AgendaTaskDto>([], null, "v1", 200) { IsAnchoredWindow = true });
        });
        var read = () => CreateAgenda(transport).ReadTasksPageAsync("my-plate", new() { BeforeTaskId = 77 },
            new() { Cursor = "prior" }, default, new(7, 1));
        if (supported) Assert.True((await read()).IsAnchoredWindow);
        else await Assert.ThrowsAsync<InvalidOperationException>(read);
        Assert.Equal(supported ? 1 : 0, reads);
    }

    [Fact]
    public async Task SchedulerKeepsPreparationIdentityAndRetryAfterWithoutLegacyFallback()
    {
        var projection = Guid.NewGuid();
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, ["schedule", "schedule-occurrence-ordinals"]));
            Assert.EndsWith("/agenda/schedule", request.RequestUri.AbsolutePath);
            Assert.Contains($"projectionId={projection:D}", request.RequestUri.Query);
            var response = Json(new ScheduleProjectionStatusDto(projection, "processing", "/status", 12, 0, null, DateTimeOffset.UtcNow.AddMinutes(5)));
            response.StatusCode = HttpStatusCode.Accepted;
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(7));
            return response;
        });
        var result = await CreateAgenda(transport).ReadSchedulePageAsync(new(), new(), projection, default, new(7, 1));
        Assert.Null(result.Page);
        Assert.Equal(projection, result.Preparation!.ProjectionId);
        Assert.Equal(TimeSpan.FromSeconds(7), result.RetryAfter);
    }

    [Fact]
    public async Task SchedulerAbsentCapabilityRejectsWithoutReadingAnAggregateFallback()
    {
        var calls = 0;
        using var transport = new Handler(request =>
        {
            calls++;
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.EndsWith("capabilities", request.RequestUri!.AbsolutePath);
            return new(HttpStatusCode.NotFound);
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateAgenda(transport)
            .ReadSchedulePageAsync(new(), new(), null, default, new(7, 1)));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("today-due")]
    [InlineData("today-overdue")]
    [InlineData("calendar")]
    public async Task AgendaDateSectionsUsePinnedModernPages(string section)
    {
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, ["agenda-tasks"]));
            Assert.EndsWith($"/agenda/{section}/tasks", request.RequestUri.AbsolutePath);
            return Json(new PageDto<AgendaTaskDto>([new() { Id = 77 }], "more", "v1", 200));
        });
        var page = await CreateAgenda(transport).ReadTasksPageAsync(section, new(), new(), default, new(7, 1));
        Assert.Equal("more", page.NextCursor);
        Assert.Equal(200, page.TotalCount);
    }

    [Fact]
    public async Task TodaySummaryIsBoundedAndKeepsAuthoritativeCounts()
    {
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, ["agenda-summary"]));
            Assert.EndsWith("/agenda/today/summary", request.RequestUri.AbsolutePath);
            return Json(new TodaySummaryDto([], [], [], 1000, 2000, "v1"));
        });
        var summary = await CreateAgenda(transport).ReadTodaySummaryAsync(new(), default, new(7, 1));
        Assert.Equal(1000, summary.DueTodayCount);
        Assert.Equal(2000, summary.OverdueCount);
    }

    [Fact]
    public async Task AgendaBoardsDiscoverBeyondLoadedTasksUsingPinnedSearch()
    {
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, ["agenda-boards"]));
            Assert.EndsWith("/agenda/boards", request.RequestUri.AbsolutePath);
            Assert.Contains("query=far%20board", request.RequestUri.Query);
            return Json(new PageDto<AgendaBoardSummaryDto>([], "more", "v1", 200));
        });
        var page = await CreateAgenda(transport).ReadBoardsPageAsync(new() { Query = "far board" }, new(), default, new(7, 1));
        Assert.Equal(200, page.TotalCount);
        Assert.Equal("more", page.NextCursor);
    }

    [Fact]
    public async Task AgendaUsesBoundedRouteFiltersAndPinnedAccount()
    {
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, ["agenda-tasks"]));
            Assert.EndsWith("/agenda/my-plate/tasks", request.RequestUri.AbsolutePath);
            Assert.Contains("query=far%20match", request.RequestUri.Query);
            Assert.Contains("cursor=next", request.RequestUri.Query);
            return Json(new PageDto<AgendaTaskDto>([new() { Id = 77 }], null, "v1", 200));
        });
        var page = await CreateAgenda(transport).ReadTasksPageAsync("my-plate", new() { Query = "far match" },
            new() { Cursor = "next" }, default, new(7, 1));
        Assert.Equal(200, page.TotalCount);
        Assert.Equal(77, Assert.Single(page.Items).Id);
    }

    [Theory]
    [InlineData("tasks")]
    [InlineData("summary")]
    [InlineData("boards")]
    public async Task AgendaAbsentCapabilityRejectsWithoutAggregateFallback(string collection)
    {
        var calls = 0;
        using var transport = new Handler(request =>
        {
            calls++;
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.EndsWith("capabilities", request.RequestUri!.AbsolutePath);
            return new(HttpStatusCode.NotFound);
        });
        var agenda = CreateAgenda(transport);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            switch (collection)
            {
                case "tasks": await agenda.ReadTasksPageAsync("my-plate", new(), new(), default, new(7, 1)); break;
                case "summary": await agenda.ReadTodaySummaryAsync(new(), default, new(7, 1)); break;
                case "boards": await agenda.ReadBoardsPageAsync(new(), new(), default, new(7, 1)); break;
            }
        });
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task AgendaDependencyOrAuthorizationFailureNeverFallsBack(HttpStatusCode status)
    {
        var calls = 0;
        using var transport = new Handler(_ => { calls++; return new(status); });
        await Assert.ThrowsAsync<KanbanApiException>(() => CreateAgenda(transport)
            .ReadTasksPageAsync("my-plate", new(), new(), default, new(7, 1)));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task PresentUnsupportedAgendaCapabilityFailsExplicitly()
    {
        using var transport = new Handler(_ => Json(new PagingCapabilitiesDto(1, 50, 100, ["boards"])));
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateAgenda(transport)
            .ReadTasksPageAsync("my-plate", new(), new(), default, new(7, 1)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task StandardQuickBoardSeeksUseCanonicalTypedRouteAndRequireWindowCapability(bool before, bool supported)
    {
        var reads = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, supported
                    ? ["agenda-boards", "agenda-standard-windows"] : ["agenda-boards"]));
            reads++;
            Assert.EndsWith("/agenda/boards", request.RequestUri.AbsolutePath);
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            Assert.Equal("current", query["scope"]);
            Assert.Equal("11", query["workspaceId"]);
            Assert.Equal("exact search", query["query"]);
            Assert.Equal("Standard", query["policy"]);
            Assert.Equal("revision/2", query["collectionVersion"]);
            Assert.Equal("50", query["pageSize"]);
            Assert.Equal("777", query[before ? "beforeBoardId" : "anchorBoardId"]);
            Assert.Null(query[before ? "anchorBoardId" : "beforeBoardId"]);
            return Json(new PageDto<AgendaBoardSummaryDto>([], null, "revision/2", 1000, IsAnchoredWindow: true));
        });
        var read = () => CreateAgenda(transport).ReadBoardChoicesPageAsync(new()
        {
            WorkspaceId = 11, Query = "exact search", CollectionVersion = "revision/2",
            AnchorBoardId = before ? null : 777, BeforeBoardId = before ? 777 : null
        }, new() { PageSize = 50 }, default, new(7, 1));
        if (supported) Assert.True((await read()).IsAnchoredWindow);
        else await Assert.ThrowsAsync<InvalidOperationException>(read);
        Assert.Equal(supported ? 1 : 0, reads);
    }

    private static RemoteAgendaService CreateAgenda(HttpMessageHandler transport)
    {
        var handler = new AuthHeaderHandler(new TokenProvider("ambient-token")) { InnerHandler = transport };
        return new(new KanbanApiClient(new HttpClient(handler) { BaseAddress = new("https://paging.test/") }),
            DispatchProxy.Create<IWorkspaceContext, BoardsDiscoveryPagingTests.Source>(), null!,
            DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>(), new TokenProvider("owner-token"));
    }
}
