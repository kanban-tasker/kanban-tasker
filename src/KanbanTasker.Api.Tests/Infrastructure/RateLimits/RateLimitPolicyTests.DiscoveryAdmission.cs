using KanbanTasker.Api.Controllers;
using KanbanTasker.Api.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Tests;

public sealed class RateLimitPolicyTests
{
    [Fact]
    public async Task DiscoveryAdmission_OverridesOnlyTheExplicitDiscoveryActions()
    {
        // Resolve the actual MVC endpoint metadata without loading operator configuration or starting workers.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(PagingController).Assembly);
        builder.Services.AddApiVersioning().AddMvc();
        builder.Services.Configure<ApiRateLimitOptions>(builder.Configuration.GetSection("RateLimits"));
        await using var app = builder.Build();
        app.MapControllers();

        var options = app.Services.GetRequiredService<IOptions<ApiRateLimitOptions>>().Value;
        Assert.Equal(1200, options.CollectionRead.PermitLimit);
        Assert.Equal(2400, options.AuthenticatedGlobal.PermitLimit);
        Assert.Equal(20, options.CapabilityRead.PermitLimit);
        Assert.Equal(20, options.WorkspaceDiscovery.PermitLimit);
        Assert.All(new[] { options.AuthenticatedGlobal, options.CollectionRead, options.CapabilityRead, options.WorkspaceDiscovery }, bucket =>
        {
            Assert.Equal(60, bucket.WindowSeconds);
            Assert.Equal(0, bucket.QueueLimit);
        });

        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .Where(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo.AsType()
                == typeof(PagingController)).ToArray();

        Assert.NotEmpty(endpoints);
        foreach (var endpoint in endpoints)
        {
            var action = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()!;
            var expected = action.ActionName switch
            {
                nameof(PagingController.Capabilities) => ApiRateLimitPolicies.CapabilityRead,
                nameof(PagingController.Workspaces) or nameof(PagingController.ExportWorkspaces) => ApiRateLimitPolicies.WorkspaceDiscovery,
                _ => ApiRateLimitPolicies.CollectionRead
            };

            Assert.Null(endpoint.Metadata.GetMetadata<DisableRateLimitingAttribute>());
            Assert.Equal(expected, endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName);
            if (expected != ApiRateLimitPolicies.CollectionRead)
            {
                Assert.Equal(new[] { "GET" }, endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods);
            }
        }

        Assert.Single(endpoints, endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()!
            .ActionName == nameof(PagingController.Capabilities));
        Assert.Single(endpoints, endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()!
            .ActionName == nameof(PagingController.Workspaces));
        Assert.Single(endpoints, endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()!
            .ActionName == nameof(PagingController.ExportWorkspaces));
    }
}
