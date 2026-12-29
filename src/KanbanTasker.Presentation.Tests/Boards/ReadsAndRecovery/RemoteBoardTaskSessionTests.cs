using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Fact]
    public async Task ChecklistAndAttachmentPagesUsePinnedRoutesAndRejectForeignChildren()
    {
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/attachments")) return Json(new PageDto<TaskAttachmentDto>([new() { Id = 3, TaskId = 9 }], null, "v1", 1));
            if (path.EndsWith("/steps")) return Json(new PageDto<TaskStepDto>([new() { Id = 2, TaskId = 9 }], null, "v1", 1));
            if (path.EndsWith("/steps/append")) return Json(new TaskStepAppendResultDto(new() { Id = 4, TaskId = 9, Position = 106 }, "v2"));
            return Json(new TaskStepDto { Id = 2, TaskId = 9 });
        });
        var reader = Create(transport);
        Assert.Single((await reader.ReadStepsPageAsync(11, 9, new(), default, new(7, 1))).Items);
        Assert.Single((await reader.ReadAttachmentsPageAsync(11, 9, new(), default, new(7, 1))).Items);
        Assert.Equal(2, (await reader.ReadOwnedStepAsync(11, 9, 2, default, new(7, 1))).Id);
        Assert.Equal(106, (await reader.AppendOwnedStepAsync(11, 9, new("New", "v1"), default, new(7, 1))).Step.Position);

        using var foreign = new Handler(_ => Json(new PageDto<TaskStepDto>([new() { Id = 2, TaskId = 999 }], null, "v1", 1)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(foreign).ReadStepsPageAsync(11, 9, new(), default, new(7, 1)));
    }

    [Fact]
    public async Task IncrementalColumnMutationsPinOwnershipAndRejectWrongBoardResponses()
    {
        var calls = new List<string>();
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.Equal(HttpMethod.Post, request.Method);
            var path = request.RequestUri!.AbsolutePath;
            Assert.StartsWith("/api/v1/workspaces/11/boards/7/columns/", path);
            calls.Add(path);
            return path.EndsWith("/write")
                ? Json(new ColumnMutationResultDto(new() { Id = 8, BoardId = 7, ColumnName = "Saved", Position = 107 }, "2"))
                : Json(new ColumnMutationResultDto(null, "3"));
        });
        var reader = Create(transport);
        var saved = await reader.WriteOwnedColumnAsync(11, 7, new(new() { ColumnName = "Saved" }, "1"), default, new(7, 1));
        Assert.Equal(107, saved.Column!.Position);
        await reader.ReorderOwnedColumnsAsync(11, 7, new("2", [new(8, Direction: -1)]), default, new(7, 1));
        await reader.RemoveOwnedColumnAsync(11, 7, 8, new("3", true), default, new(7, 1));
        Assert.Equal(3, calls.Count);

        using var foreign = new Handler(_ => Json(new ColumnMutationResultDto(new() { Id = 8, BoardId = 999 }, "4")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(foreign).WriteOwnedColumnAsync(11, 7,
            new(new() { ColumnName = "Saved" }, "3"), default, new(7, 1)));
    }

    [Fact]
    public async Task BoardWindowRequiresAllMutationAndReadCapabilities()
    {
        using var compatible = new Handler(_ => Json(new PagingCapabilitiesDto(1, 50, 100,
            ["tasks", "task-metadata", "board-columns", "board-column-anchor", "task-group-move", "atomic-column-rename", "column-mutations", "task-steps", "task-attachments", "step-append", "task-before-anchors"])));
        Assert.True(await Create(compatible).SupportsBoardTaskPagesAsync(11, default, new(7, 1)));
        using var incomplete = new Handler(_ => Json(new PagingCapabilitiesDto(1, 50, 100, ["tasks", "board-columns"])));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(incomplete).SupportsBoardTaskPagesAsync(11, default, new(7, 1)));
        using var old = new Handler(_ => new(HttpStatusCode.NotFound));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(old).SupportsBoardTaskPagesAsync(11, default, new(7, 1)));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task BoardCapabilityFailureCannotPermitLegacyWholeTaskReads(HttpStatusCode status)
    {
        using var transport = new Handler(_ => new(status));
        await Assert.ThrowsAsync<KanbanApiException>(() => Create(transport).SupportsBoardTaskPagesAsync(11, default, new(7, 1)));
    }

    [Fact]
    public async Task BoardWritesAndTagMetadataPinIdentityWithoutEnumeratingColumns()
    {
        var methods = new List<HttpMethod>();
        using var transport = new Handler(request =>
        {
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            methods.Add(request.Method);
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/paging/capabilities")) return Json(new PagingCapabilitiesDto(1, 50, 100, ["tags", "task-step-field-mutations-v1"]));
            Assert.StartsWith("/api/v1/workspaces/11/", path);
            Assert.False(path.EndsWith("/columns") || path.EndsWith("/tags"), "No full catalog enumeration is allowed.");
            if (path.EndsWith("/tags/selection")) return Json(new TagSelectionDto("1", [new("Far", new() { Id = 501, WorkspaceId = 11, Name = "Far" })]));
            if (path.EndsWith("/move")) return Json(new MoveTaskResultDto { Task = new() { Id = 8, BoardId = 7 } });
            if (path.EndsWith("/steps/9/completion")) { Assert.Equal(HttpMethod.Patch, request.Method); return Json(new TaskStepDto { Id = 9, TaskId = 8 }); }
            if (path.EndsWith("/steps/9"))
            {
                Assert.Equal(HttpMethod.Delete, request.Method);
                Assert.Equal("/api/v1/workspaces/11/tasks/8/steps/9", path);
                return new(HttpStatusCode.NoContent);
            }
            if (path.EndsWith("/archive") || request.Method == HttpMethod.Delete) return new(HttpStatusCode.NoContent);
            return Json(new TaskDto { Id = 8, BoardId = 7 });
        });
        var reader = Create(transport);
        await reader.ReadEditorConfigurationAsync(11, 7, default, new(7, 1));
        Assert.Equal(501, Assert.Single(await reader.ReadSelectedTagsAsync(11, ["Far"], default, new(7, 1))).Id);
        await reader.SaveOwnedTaskAsync(11, new() { Id = 8, BoardId = 7 }, default, new(7, 1));
        await reader.MoveOwnedTaskAsync(11, 7, 8, new() { Category = "Open", ColumnGroup = "OPEN", CollectionVersion = "1" }, default, new(7, 1));
        await reader.SetOwnedStepCompletionAsync(11, new() { Id = 9, TaskId = 8 }, default, new(7, 1));
        await reader.DeleteOwnedStepAsync(11, 8, 9, default, new(7, 1));
        await reader.ArchiveOwnedTaskAsync(11, 8, default, new(7, 1));
        await reader.DeleteOwnedTaskAsync(11, 8, default, new(7, 1));
        Assert.Equal(8, methods.Count);
    }

    [Fact]
    public async Task ForeignSavedTaskCannotReplaceTheOwnedDraft()
    {
        using var transport = new Handler(_ => Json(new TaskDto { Id = 8, BoardId = 99 }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Create(transport)
            .SaveOwnedTaskAsync(11, new() { Id = 8, BoardId = 7 }, default, new(7, 1)));
    }
}
