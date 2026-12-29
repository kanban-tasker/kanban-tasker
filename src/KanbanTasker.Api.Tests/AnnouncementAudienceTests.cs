using System.Text.Json;
using KanbanTasker.Api.Billing;
using KanbanTasker.Api.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Tests;

public sealed class AnnouncementAudienceTests
{
    [Theory]
    [InlineData(false, false, "allOnly")]
    [InlineData(false, true, "allOnly")]
    [InlineData(true, false, "independent")]
    [InlineData(true, true, "managed")]
    public void AdminContextExposesAnnouncementModeWithoutReadingTheCatalog(
        bool enabled, bool managed, string expected)
    {
        var environment = Host.CreateEmptyApplicationBuilder(new() { EnvironmentName = "Test" }).Environment;
        using var client = new HttpClient();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var gateway = new RemoteBillingGateway(client, Options.Create(new BillingOptions
        {
            Enabled = enabled,
            Catalog = managed ? new CatalogPolicy() : null
        }), cache, NullLogger<RemoteBillingGateway>.Instance, null!);
        var controller = new AdminQueriesController(null!)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = Assert.IsType<OkObjectResult>(controller.Context(environment, gateway));
        var context = JsonSerializer.SerializeToElement(result.Value);

        Assert.Equal(enabled, context.GetProperty("billingEnabled").GetBoolean());
        Assert.Equal(expected, context.GetProperty("announcementAudienceMode").GetString());
        Assert.Equal("Test", context.GetProperty("environment").GetString());
        Assert.Equal("Administrator", context.GetProperty("displayName").GetString());
    }
}
