using System.Net;
using System.Reflection;
using System.Text.Json;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(200)]
    public async Task AgendaEditorMissingTagContractCannotDrainCatalogOrEnableWrites(int status)
    {
        var capabilityReads = 0;
        var catalogReads = 0;
        var writes = 0;
        var clock = new CapabilityClock();
        using var transport = new Handler(request =>
        {
            if (request.Method != HttpMethod.Get) writes++;
            switch (request.RequestUri!.AbsolutePath.Split('/').Last())
            {
                case "capabilities":
                    capabilityReads++;
                    if (capabilityReads == 1)
                        return Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata", "configured-columns", "configured-column-anchors", "tags"]));
                    return status == 200 ? Json(new PagingCapabilitiesDto(1, 50, 100, ["configured-columns"]))
                        : new((HttpStatusCode)status);
                case "metadata": return Json(new TaskMetadataDto { Id = 8, BoardId = 2, Tags = "Selected" });
                case "configured-columns": return Json(new PageDto<ConfiguredColumnDto>([], null, "v1", 0));
                case "selection":
                    clock.Now += TimeSpan.FromMinutes(1);
                    return Json(new ConfiguredColumnSelectionDto(null, "Open", "v1"));
                case "tags":
                    catalogReads++;
                    return Json(new PageDto<TaskTagDto>([new() { Id = 1, WorkspaceId = 3, Name = "Selected" }], null, "v1", 1));
                default: throw new InvalidOperationException("Unexpected editor request.");
            }
        });
        var editor = CreateAgendaEditor(transport, new(), clock);
        await editor.OpenAsync(new(new AgendaTaskDto { Id = 8, BoardId = 2, WorkspaceId = 3 }, "Board"));
        Assert.Equal(2, capabilityReads);
        Assert.False(editor.CanEdit);
        Assert.Contains("bounded tag metadata", editor.StatusText);
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(0, catalogReads);
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(200)]
    public async Task AgendaEditorMissingColumnContractCannotDrainCatalogOrEnableWrites(int status)
    {
        var catalogReads = 0;
        var writes = 0;
        using var transport = new Handler(request =>
        {
            if (request.Method != HttpMethod.Get) writes++;
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("capabilities")) return status == 200
                ? Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata", "tags"]))
                : new((HttpStatusCode)status);
            if (path.EndsWith("columns")) { catalogReads++; return Json(CanonicalCollectionFixtures.Columns([])); }
            return Json(new TaskMetadataDto { Id = 8, BoardId = 2, Title = "Retained task" });
        });
        var editor = CreateAgendaEditor(transport, new());
        await editor.OpenAsync(new(new AgendaTaskDto { Id = 8, BoardId = 2, WorkspaceId = 3 }, "Board"));
        Assert.False(editor.CanEdit);
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(0, catalogReads);
        Assert.Equal(0, writes);
    }

    [Fact]
    public async Task AgendaEditorPagesConfiguredColumnsWithoutReplacingDraftAndHidesDeniedContinuation()
    {
        var state = new MyPlatePagingTests.Fixture();
        var pages = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            switch (request.RequestUri!.AbsolutePath.Split('/').Last())
            {
                case "capabilities": return Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata", "configured-columns", "configured-column-anchors", "tags"]));
                case "metadata": return Json(new TaskMetadataDto { Id = 8, BoardId = 2, Category = "Far", Description = "Complete details" });
                case "selection": return Json(new ConfiguredColumnSelectionDto(new(200, 2, "Far", 200), "Open", "v1"));
                case "configured-columns":
                    pages++;
                    if (pages == 3) return new(HttpStatusCode.Forbidden);
                    return Json(new PageDto<ConfiguredColumnDto>([new(pages, 2, $"Column {pages}", pages)], $"next{pages}", "v1", 200));
                default: throw new InvalidOperationException("Legacy complete column requests are forbidden.");
            }
        });
        var editor = CreateAgendaEditor(transport, state);
        await editor.OpenAsync(new(new AgendaTaskDto { Id = 8, BoardId = 2, WorkspaceId = 3, Category = "Far" }, "Board"));
        Assert.True(editor.CanEdit);
        Assert.Equal("Far", editor.SelectedCategory);
        Assert.Equal(1, pages);
        var draft = editor.CurrentTask;
        draft.Description = "Unsent changes";
        await editor.LoadMoreColumnsCommand.ExecuteAsync(null);
        Assert.Equal(2, pages);
        Assert.Contains(editor.ColumnOptions, column => column.Name == "Column 2");
        Assert.Same(draft, editor.CurrentTask);
        Assert.Equal("Unsent changes", draft.Description);
        await editor.LoadMoreColumnsCommand.ExecuteAsync(null);
        Assert.False(editor.IsOpen);
        Assert.False(editor.CanEdit);
        Assert.Same(draft, editor.CurrentTask);
        Assert.Equal("Unsent changes", draft.Description);
    }

    [Fact]
    public async Task AgendaEditorHydratesCompleteMetadataAndNeverSavesDisplayedSummary()
    {
        var state = new MyPlatePagingTests.Fixture();
        var writes = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            if (request.Method == HttpMethod.Patch)
            {
                writes++;
                using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                Assert.Equal("Complete authoritative description", body.RootElement.GetProperty("description").GetString());
                return Json(new TaskDto { Id = 8, BoardId = 2, Description = "Complete authoritative description" });
            }
            return request.RequestUri!.AbsolutePath.Split('/').Last() switch
            {
                "capabilities" => Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata", "configured-columns", "configured-column-anchors", "tags"])),
                "metadata" => Json(new TaskMetadataDto { Id = 8, BoardId = 2, Description = "Complete authoritative description" }),
                "configured-columns" => Json(new PageDto<ConfiguredColumnDto>([], null, "v1", 0)),
                "selection" => Json(new ConfiguredColumnSelectionDto(null, "Open", "v1")),
                _ => throw new InvalidOperationException("No legacy full task or board read is allowed.")
            };
        });
        var editor = CreateAgendaEditor(transport, state);
        await editor.OpenAsync(new(new AgendaTaskDto { Id = 8, BoardId = 2, WorkspaceId = 3, Description = "Displayed summary" }, "Board"));
        Assert.True(editor.CanEdit);
        Assert.Equal("Complete authoritative description", editor.CurrentTask.Description);
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(1, writes);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task FailedAgendaDetailHydrationCannotLeaveSummaryEditable(HttpStatusCode status)
    {
        var writes = 0;
        using var transport = new Handler(request =>
        {
            if (request.Method != HttpMethod.Get) writes++;
            return request.RequestUri!.AbsolutePath.EndsWith("capabilities")
                ? Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata"])) : new(status);
        });
        var editor = CreateAgendaEditor(transport, new());
        await editor.OpenAsync(new(new AgendaTaskDto { Id = 8, BoardId = 2, WorkspaceId = 3 }, "Board"));
        Assert.False(editor.CanEdit);
        await editor.SaveCommand.ExecuteAsync(null);
        await editor.ArchiveCommand.ExecuteAsync(null);
        await editor.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(0, writes);
    }

    [Fact]
    public async Task OldAgendaEditorCannotWriteAfterAccountReplacement()
    {
        var state = new MyPlatePagingTests.Fixture();
        var writes = 0;
        using var transport = new Handler(request =>
        {
            if (request.Method != HttpMethod.Get) writes++;
            return request.RequestUri!.AbsolutePath.Split('/').Last() switch
            {
                "capabilities" => Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata", "configured-columns", "configured-column-anchors", "tags"])),
                "metadata" => Json(new TaskMetadataDto { Id = 8, BoardId = 2 }),
                "selection" => Json(new ConfiguredColumnSelectionDto(null, "Open", "v1")),
                _ => Json(new PageDto<ConfiguredColumnDto>([], null, "v1", 0))
            };
        });
        var editor = CreateAgendaEditor(transport, state);
        await editor.OpenAsync(new(new AgendaTaskDto { Id = 8, BoardId = 2, WorkspaceId = 3 }, "Board"));
        Assert.True(editor.CanEdit);
        state.ChangeAccount();
        await editor.SaveCommand.ExecuteAsync(null);
        await editor.ArchiveCommand.ExecuteAsync(null);
        await editor.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(0, writes);
    }

    private static AgendaTaskEditorViewModel CreateAgendaEditor(HttpMessageHandler transport, MyPlatePagingTests.Fixture state,
        TimeProvider? capabilityClock = null, IApiAccessTokenProvider? tokens = null)
    {
        var handler = new AuthHeaderHandler(new TokenProvider("ambient-token")) { InnerHandler = transport };
        return new(EditorProxy<ITaskServices>(state), EditorProxy<IBoardServices>(state), EditorProxy<ITagServices>(state),
            EditorProxy<IWorkspaceSelectionService>(state), EditorProxy<IBackendAvailabilityService>(state),
            new KanbanApiClient(new HttpClient(handler) { BaseAddress = new("https://paging.test/") }, capabilityClock ?? TimeProvider.System),
            EditorProxy<INavigationService>(state), EditorProxy<IBackendSessionService>(state), tokens ?? new TokenProvider("owner-token"));
    }

    private static T EditorProxy<T>(MyPlatePagingTests.Fixture state) where T : class
    {
        var result = DispatchProxy.Create<T, MyPlatePagingTests.FixtureProxy>();
        ((MyPlatePagingTests.FixtureProxy)(object)result).State = state;
        return result;
    }
}
