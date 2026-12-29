using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteBoardPagingTests
{
    [Theory]
    [InlineData("boards", 404)]
    [InlineData("boards", 405)]
    [InlineData("metadata", 404)]
    [InlineData("metadata", 200)]
    [InlineData("activity", 404)]
    [InlineData("activity", 200)]
    [InlineData("notes", 405)]
    [InlineData("task-support", 404)]
    [InlineData("board-support", 405)]
    public async Task MissingOrUnadvertisedContractStopsWithoutASecondRead(string operation, int status)
    {
        var calls = 0;
        using var transport = new Handler(request =>
        {
            calls++;
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.EndsWith("/paging/capabilities", request.RequestUri!.AbsolutePath);
            return status == 200 ? Json(new PagingCapabilitiesDto(1, 50, 100, [])) : new((HttpStatusCode)status);
        });
        var reader = Create(transport);
        async Task Read()
        {
            switch (operation)
            {
                case "boards": await reader.ReadBoardsPageAsync(11, new(), new(), default, new(7, 1)); break;
                case "metadata": await reader.ReadBoardMetadataAsync(11, 7, default, new(7, 1)); break;
                case "activity": await reader.ReadActivityPageAsync(11, 8, new(), default, new(7, 1)); break;
                case "notes": await reader.ReadNoteHistoryPageAsync(11, 8, new(), default, new(7, 1)); break;
                case "task-support": await reader.SupportsTaskPagesAsync(11, default, new(7, 1)); break;
                case "board-support": await reader.SupportsBoardTaskPagesAsync(11, default, new(7, 1)); break;
            }
        }
        await Assert.ThrowsAsync<InvalidOperationException>(Read);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task FailedContractReadCannotBecomeTaskSupportOrStartOtherReads(int status)
    {
        var calls = 0;
        using var transport = new Handler(_ => { calls++; return new((HttpStatusCode)status); });
        await Assert.ThrowsAsync<KanbanApiException>(() => Create(transport).SupportsTaskPagesAsync(11, default, new(7, 1)));
        Assert.Equal(1, calls);
    }
}
