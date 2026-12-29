using System.Net;
using System.Reflection;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.ViewModels;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Fact]
    public async Task SchedulerInlineEditorOpensWithoutAvailableTagSelection()
    {
        var tagReads = 0;
        using var transport = new Handler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/tags/", StringComparison.Ordinal))
            {
                tagReads++;
                return new(HttpStatusCode.ServiceUnavailable);
            }

            return path.Split('/').Last() switch
            {
                "capabilities" => Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata", "configured-columns", "configured-column-anchors"])),
                "metadata" => Json(new TaskMetadataDto
                {
                    Id = 8, BoardId = 2, Title = "Task", Tags = "Exact",
                    TagDisplay = [new(9, "Exact", 3, "Exact", "#123456")]
                }),
                "selection" => Json(new ConfiguredColumnSelectionDto(null, "Open", "v1")),
                "configured-columns" => Json(new PageDto<ConfiguredColumnDto>([], null, "v1", 0)),
                _ => throw new InvalidOperationException(path)
            };
        });
        var model = CreateSchedulerEditor(transport, new());
        await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto
            { TaskId = 8, BoardId = 2, WorkspaceId = 9 });

        Assert.True(model.IsEditorOpen);
        Assert.True(model.SaveTaskCommand.CanExecute(null));
        Assert.Equal("#123456", Assert.Single(model.CurrentTask.TagDisplay!).ColorHex);
        Assert.Equal(0, tagReads);
        model.Deactivate();
    }

    [Theory]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(200)]
    public async Task SchedulerEditorMissingColumnContractCannotDrainCatalogOrEnableWrites(int status)
    {
        var catalogReads = 0;
        var writes = 0;
        using var transport = new Handler(request =>
        {
            if (request.Method != HttpMethod.Get) writes++;
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("capabilities")) return status == 200
                ? Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata"]))
                : new((HttpStatusCode)status);
            if (path.EndsWith("columns")) { catalogReads++; return Json(CanonicalCollectionFixtures.Columns([])); }
            return Json(new TaskMetadataDto { Id = 8, BoardId = 2, Title = "Retained task" });
        });
        var model = CreateSchedulerEditor(transport, new());
        await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto
            { TaskId = 8, BoardId = 2, WorkspaceId = 9 });
        Assert.False(model.SaveTaskCommand.CanExecute(null));
        await model.SaveTaskCommand.ExecuteAsync(null);
        Assert.Equal(0, catalogReads);
        Assert.Equal(0, writes);
        model.Deactivate();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SchedulerEditorPreservesMetadataAndWorkspaceWhileDeviceZoneChanges(bool changeZone)
    {
        var fixture = new TaskSchedulerPagingTests.Fixture();
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Honolulu");
        var end = DateTimeOffset.Parse("2026-11-12T00:00:00Z");
        var writes = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri!.AbsolutePath.EndsWith("capabilities"))
                return Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata", "configured-columns", "configured-column-anchors"]));
            Assert.Contains("/workspaces/9/", request.RequestUri.AbsolutePath);
            if (request.Method == HttpMethod.Patch)
            {
                writes++;
                using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                Assert.Equal("Full description", body.RootElement.GetProperty("description").GetString());
                Assert.Equal(DateTimeOffset.Parse("2026-11-11T23:30:00Z"), body.RootElement.GetProperty("startAt").GetDateTimeOffset());
                Assert.Equal(end, body.RootElement.GetProperty("endAt").GetDateTimeOffset());
                return Json(new TaskDto { Id = 8, BoardId = 2 });
            }
            return request.RequestUri.AbsolutePath.Split('/').Last() switch
            {
                "metadata" => Json(new TaskMetadataDto { Id = 8, BoardId = 2, Title = "Task", Description = "Full description", StartAt = end.AddHours(-1), EndAt = end }),
                "selection" => Json(new ConfiguredColumnSelectionDto(null, "Open", "v1")),
                "configured-columns" => Json(new PageDto<ConfiguredColumnDto>([], null, "v1", 0)),
                _ => throw new InvalidOperationException(request.RequestUri.AbsolutePath)
            };
        });
        var model = CreateSchedulerEditor(transport, fixture, timeZoneProvider: () => zone);
        await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto
            { TaskId = 8, BoardId = 2, WorkspaceId = 9, DescriptionPreview = "Truncated" });
        Assert.True(model.SaveTaskCommand.CanExecute(null));
        Assert.Equal("Full description", model.CurrentTask.Description);
        model.EditorStartTime += TimeSpan.FromMinutes(30);
        if (changeZone)
        {
            var originalToday = model.TodayDayNumber;
            var selected = model.SelectedDate;
            zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Kiritimati");
            await model.RefreshTimeZoneAsync();
            Assert.Equal(originalToday + 1, model.TodayDayNumber);
            Assert.Equal(selected, model.SelectedDate);
            Assert.True(model.IsEditorOpen);
            Assert.True(model.SaveTaskCommand.CanExecute(null));
        }
        await model.SaveTaskCommand.ExecuteAsync(null);
        Assert.Equal(1, writes);
        model.Deactivate();
    }

    [Fact]
    public async Task SchedulerFailedMetadataCannotEnablePreviewWrite()
    {
        var writes = 0;
        using var transport = new Handler(request =>
        {
            if (request.Method != HttpMethod.Get) writes++;
            return request.RequestUri!.AbsolutePath.EndsWith("capabilities")
                ? Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata"])) : new(HttpStatusCode.ServiceUnavailable);
        });
        var model = CreateSchedulerEditor(transport, new());
        await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto { TaskId = 8, BoardId = 2, WorkspaceId = 9 });
        Assert.False(model.SaveTaskCommand.CanExecute(null));
        await model.SaveTaskCommand.ExecuteAsync(null);
        Assert.Equal(0, writes);
        model.Deactivate();
    }

    [Fact]
    public async Task SchedulerAccountReplacementClosesLoadedEditorBeforeAnyWrite()
    {
        var fixture = new TaskSchedulerPagingTests.Fixture();
        var writes = 0;
        using var transport = new Handler(request =>
        {
            if (request.Method != HttpMethod.Get) writes++;
            return request.RequestUri!.AbsolutePath.Split('/').Last() switch
            {
                "capabilities" => Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata", "configured-columns", "configured-column-anchors"])),
                "metadata" => Json(new TaskMetadataDto { Id = 8, BoardId = 2, Title = "Task" }),
                "selection" => Json(new ConfiguredColumnSelectionDto(null, "Open", "v1")),
                "configured-columns" => Json(new PageDto<ConfiguredColumnDto>([], null, "v1", 0)),
                _ => throw new InvalidOperationException(request.RequestUri.AbsolutePath)
            };
        });
        var model = CreateSchedulerEditor(transport, fixture);
        await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto { TaskId = 8, BoardId = 2, WorkspaceId = 9 });
        fixture.Owner.ChangeAccount();
        Assert.False(model.IsEditorOpen);
        await model.SaveTaskCommand.ExecuteAsync(null);
        Assert.Equal(0, writes);
        model.Deactivate();
    }

    [Fact]
    public async Task SchedulerColumnsPreserveOffPageSelectionDraftAndClearDeniedContent()
    {
        var reads = 0;
        using var transport = new Handler(request => request.RequestUri!.AbsolutePath.Split('/').Last() switch
        {
            "capabilities" => Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata", "configured-columns", "configured-column-anchors"])),
            "metadata" => Json(new TaskMetadataDto { Id = 8, BoardId = 2, Title = "Task", Category = "Far" }),
            "selection" => Json(new ConfiguredColumnSelectionDto(new(200, 2, "Far", 200), "Open", "v1")),
            "configured-columns" => ++reads switch
            {
                1 => Json(new PageDto<ConfiguredColumnDto>([new(1, 2, "Open", 0)], "next", "v1", 200)),
                2 => Json(new PageDto<ConfiguredColumnDto>([new(2, 2, "Later", 1)], "again", "v1")),
                _ => new(HttpStatusCode.Forbidden)
            },
            _ => throw new InvalidOperationException(request.RequestUri.AbsolutePath)
        });
        var model = CreateSchedulerEditor(transport, new());
        await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto { TaskId = 8, BoardId = 2, WorkspaceId = 9 });
        Assert.True(model.IsEditorOpen);
        Assert.Equal("Far", model.CurrentTask.Category);
        Assert.Contains("Far", model.ColumnNames);
        Assert.Equal(1, reads);
        var draft = model.CurrentTask;
        draft.Description = "Unsent edit";
        await model.LoadMoreColumnsCommand.ExecuteAsync(null);
        Assert.Contains("Later", model.ColumnNames);
        Assert.Same(draft, model.CurrentTask);
        Assert.Equal("Far", draft.Category);
        await model.LoadMoreColumnsCommand.ExecuteAsync(null);
        Assert.False(model.IsEditorOpen);
        Assert.False(model.SaveTaskCommand.CanExecute(null));
        Assert.Empty(model.ColumnNames);
        Assert.Same(draft, model.CurrentTask);
        Assert.Equal("Unsent edit", draft.Description);
        model.Deactivate();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.PaymentRequired)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task SchedulerContinuationDenialRetiresCalendarAndSuspendsUnsentEditor(HttpStatusCode status)
    {
        var fixture = new TaskSchedulerPagingTests.Fixture();
        var readyContinuation = fixture.Next;
        var writes = 0;
        using var transport = SchedulerDraftTransport(() => writes++);
        var model = CreateSchedulerEditor(transport, fixture);
        await model.RefreshAsync();
        await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto
            { TaskId = 8, BoardId = 2, WorkspaceId = 9 });
        Assert.True(model.SaveTaskCommand.CanExecute(null));
        var draft = model.CurrentTask;
        draft.Description = "Unsent editor text";

        fixture.Next = Task.FromException<SchedulePageReadResult>(new KanbanApiException(status, "Denied"));
        await model.RefreshAsync();

        Assert.Empty(model.Occurrences);
        Assert.Empty(model.SchedulePages.Items);
        Assert.Empty(model.ColumnNames);
        Assert.False(model.IsEditorOpen);
        Assert.False(model.IsLoading);
        Assert.False(model.IsSaving);
        Assert.False(model.IsScheduleResultComplete);
        Assert.False(model.SchedulePages.CanLoadMore);
        Assert.False(model.SaveTaskCommand.CanExecute(null));
        Assert.Same(draft, model.CurrentTask);
        Assert.Equal("Unsent editor text", draft.Description);
        Assert.Contains("no longer accessible", model.LoadErrorMessage);
        await model.SaveTaskCommand.ExecuteAsync(null);
        Assert.Equal(0, writes);
        Assert.Equal(4, fixture.Requests);

        fixture.Next = readyContinuation;
        await model.RefreshAsync();
        Assert.Equal(2, model.Occurrences.Count);
        Assert.Empty(model.LoadErrorMessage);
        Assert.False(model.SaveTaskCommand.CanExecute(null));
        Assert.Same(draft, model.CurrentTask);
        Assert.Equal(6, fixture.Requests);
        model.Deactivate();
    }

    [Fact]
    public async Task SchedulerTransientContinuationKeepsCalendarAndUnsentEditor()
    {
        var fixture = new TaskSchedulerPagingTests.Fixture();
        using var transport = SchedulerDraftTransport(() => { });
        var model = CreateSchedulerEditor(transport, fixture);
        await model.RefreshAsync();
        await ((IAsyncRelayCommand)model.OpenOccurrenceCommand).ExecuteAsync(new ScheduleOccurrenceDto
            { TaskId = 8, BoardId = 2, WorkspaceId = 9 });
        var draft = model.CurrentTask;
        draft.Description = "Unsent editor text";

        fixture.Next = Task.FromException<SchedulePageReadResult>(new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Outage"));
        await model.RefreshAsync();

        Assert.Single(model.Occurrences);
        Assert.Single(model.SchedulePages.Items);
        Assert.True(model.IsEditorOpen);
        Assert.True(model.SaveTaskCommand.CanExecute(null));
        Assert.Same(draft, model.CurrentTask);
        Assert.Equal("Unsent editor text", draft.Description);
        Assert.True(model.HasLoadError);
        model.Deactivate();
    }

    private static Handler SchedulerDraftTransport(Action onWrite) => new(request =>
    {
        if (request.Method != HttpMethod.Get) onWrite();
        return request.RequestUri!.AbsolutePath.Split('/').Last() switch
        {
            "capabilities" => Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata", "configured-columns", "configured-column-anchors"])),
            "metadata" => Json(new TaskMetadataDto { Id = 8, BoardId = 2, Title = "Task", Category = "Open" }),
            "selection" => Json(new ConfiguredColumnSelectionDto(new(1, 2, "Open", 0), "Open", "v1")),
            "configured-columns" => Json(new PageDto<ConfiguredColumnDto>([new(1, 2, "Open", 0)], null, "v1", 1)),
            _ => throw new InvalidOperationException(request.RequestUri.AbsolutePath)
        };
    });

    private static TaskSchedulerViewModel CreateSchedulerEditor(HttpMessageHandler transport, TaskSchedulerPagingTests.Fixture fixture,
        IApiAccessTokenProvider? tokens = null, Func<TimeZoneInfo>? timeZoneProvider = null)
    {
        T Source<T>() where T : class
        {
            var result = DispatchProxy.Create<T, TaskSchedulerPagingTests.SchedulerProxy>();
            ((TaskSchedulerPagingTests.SchedulerProxy)(object)result).Fixture = fixture;
            ((TaskSchedulerPagingTests.SchedulerProxy)(object)result).State = fixture.Owner;
            return result;
        }
        var handler = new AuthHeaderHandler(new TokenProvider("ambient-token")) { InnerHandler = transport };
        return new(Source<IBoardServices>(), Source<ITaskServices>(), Source<MyPlatePagingTests.IPagedAgenda>(),
            Source<ISettingsService>(), Source<IBackendSessionService>(), Source<IWorkspaceSelectionService>(),
            new KanbanApiClient(new HttpClient(handler) { BaseAddress = new("https://paging.test/") }), tokens ?? new TokenProvider("owner-token"), timeZoneProvider);
    }
}
