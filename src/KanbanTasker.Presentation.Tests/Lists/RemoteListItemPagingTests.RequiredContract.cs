using System.Net;
using System.Net.Http.Json;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class RemoteListItemPagingTests
{
    [Theory]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(200)]
    [InlineData(401)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task MissingContractNeverDrainsCopyDestinationCatalogs(int status)
    {
        var calls = 0;
        using var transport = new Handler(request =>
        {
            calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.EndsWith("/paging/capabilities", request.RequestUri!.AbsolutePath);
            return status == 200
                ? new(HttpStatusCode.OK) { Content = JsonContent.Create(new PagingCapabilitiesDto(1, 50, 100, [])) }
                : new((HttpStatusCode)status);
        });
        var read = () => Create(transport).ReadFirstTaskDestinationAsync(11, new(7, 1), default);
        if (status is 200 or 404 or 405) await Assert.ThrowsAsync<InvalidOperationException>(read);
        else await Assert.ThrowsAsync<KanbanApiException>(read);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(200)]
    [InlineData(401)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task MissingContractCannotAuthorizeListCreationOrFullCatalogFallback(int status)
    {
        var calls = 0;
        using var transport = new Handler(request =>
        {
            calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("owner-token", request.Headers.Authorization?.Parameter);
            Assert.EndsWith("/paging/capabilities", request.RequestUri!.AbsolutePath);
            return status == 200
                ? new(HttpStatusCode.OK) { Content = JsonContent.Create(new PagingCapabilitiesDto(1, 50, 100, [])) }
                : new((HttpStatusCode)status);
        });
        var reader = Create(transport);
        var save = () => reader.SaveListAsync(11, new() { Name = "Never written", SortOrder = 900 }, new(7, 1), default);
        var catalog = () => reader.SupportsCatalogAsync(11, new(7, 1), default);
        if (status is 200 or 404 or 405)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(save);
            await Assert.ThrowsAsync<InvalidOperationException>(catalog);
        }
        else
        {
            await Assert.ThrowsAsync<KanbanApiException>(save);
            await Assert.ThrowsAsync<KanbanApiException>(catalog);
        }
        Assert.Equal(status == 200 ? 1 : 2, calls);
    }
}
