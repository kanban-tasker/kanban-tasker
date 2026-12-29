using System.Security.Claims;
using KanbanTasker.Api.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Tests;

public sealed class AdminAuthorizationTests
{
    private sealed class TestHttpContextAccessor : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }

    [Fact]
    public void OperatorAccessFollowsCurrentAssignmentAndRole()
    {
        var tenant = Guid.NewGuid().ToString();
        var user = Guid.NewGuid().ToString();
        var options = new AdminAccessOptions { TenantId = tenant, OperatorObjectIds = [user] };
        ClaimsPrincipal Identity(string tid, string oid, string role) => new(new ClaimsIdentity(
            [new Claim("tid", tid), new Claim("oid", oid), new Claim("roles", role), new Claim("scp", "access_as_user")],
            "MicrosoftBearer"));

        var assigned = Identity(tenant, user, "Kanban.Admin");
        Assert.True(AdminAccessHandler.IsAllowed(assigned, options));
        Assert.False(AdminAccessHandler.IsAllowed(Identity(Guid.NewGuid().ToString(), user, "Kanban.Admin"), options));
        Assert.False(AdminAccessHandler.IsAllowed(Identity(tenant, Guid.NewGuid().ToString(), "Kanban.Admin"), options));
        Assert.False(AdminAccessHandler.IsAllowed(Identity(tenant, user, "Member"), options));
        options.OperatorObjectIds = [];
        Assert.False(AdminAccessHandler.IsAllowed(assigned, options));
    }

    [Fact]
    public async Task WorkspaceOnlyInstallationHasNoOperatorSession()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddAuthentication();
        using var app = builder.Build();
        var http = new DefaultHttpContext { RequestServices = app.Services };
        var handler = new AdminAccessHandler(new TestHttpContextAccessor { HttpContext = http },
            builder.Environment, builder.Configuration, Options.Create(new AdminAccessOptions()));
        var workspace = new ClaimsPrincipal(new ClaimsIdentity([new Claim("kt_uid", "1")], "Workspace"));
        var context = new AuthorizationHandlerContext([new AdminAccessRequirement()], workspace, http);

        await handler.HandleAsync(context);

        Assert.False(context.HasSucceeded);
    }
}
