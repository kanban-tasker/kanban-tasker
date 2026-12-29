using System.Net;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AgendaEditorReadsOnlyHydratedTaskTagsAndNeverFallsBackAfterDeniedLookup(bool denied)
    {
        var state = new MyPlatePagingTests.Fixture();
        var tagLookups = 0;
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/tags/selection"))
            {
                tagLookups++;
                Assert.Contains("Only", request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                Assert.DoesNotContain("Summary", request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                return denied ? new(HttpStatusCode.Forbidden) : Json(new TagSelectionDto("v1",
                    [new("Only", new() { Id = 11, WorkspaceId = 3, Name = "Only", ColorHex = "#123456" })]));
            }
            return path.Split('/').Last() switch
            {
                "capabilities" => Json(new PagingCapabilitiesDto(1, 50, 100, ["task-metadata", "configured-columns", "configured-column-anchors", "tags"])),
                "metadata" => Json(new TaskMetadataDto { Id = 8, BoardId = 2, Tags = "Only" }),
                "selection" => Json(new ConfiguredColumnSelectionDto(null, "Open", "v1")),
                "configured-columns" => Json(new PageDto<ConfiguredColumnDto>([], null, "v1", 0)),
                _ => throw new InvalidOperationException("Complete catalog enumeration is forbidden.")
            };
        });
        var editor = CreateAgendaEditor(transport, state);
        await editor.OpenAsync(new(new AgendaTaskDto { Id = 8, BoardId = 2, WorkspaceId = 3, Tags = "Summary" }, "Board"));
        Assert.Equal(1, tagLookups);
        Assert.Equal(!denied, editor.CanEdit);
        if (denied) return;
        Assert.Equal("#123456", Assert.Single(editor.CurrentTaskTagChips).ColorHex);
        var draft = editor.CurrentTask;
        Assert.True(editor.TryApplyTagSelection(draft, [new() { Id = 12, WorkspaceId = 3, Name = "Chosen", ColorHex = "#654321" }]));
        Assert.Equal("#654321", Assert.Single(editor.CurrentTaskTagChips).ColorHex);
        state.ChangeAccount();
        Assert.False(editor.TryApplyTagSelection(draft, [new() { Name = "Old dialog" }]));
        Assert.Equal("Chosen", draft.Tags);
    }
}
