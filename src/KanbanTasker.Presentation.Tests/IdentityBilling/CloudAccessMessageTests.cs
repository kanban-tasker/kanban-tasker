using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class CloudAccessMessageTests
{
    [Theory]
    [InlineData("max_workspaces", "workspace limit")]
    [InlineData("max_boards", "board limit")]
    [InlineData("max_tasks", "task limit")]
    [InlineData("max_lists", "list limit")]
    [InlineData("max_list_items", "list item limit")]
    [InlineData("attachments.enabled", "does not allow attachments")]
    [InlineData("attachments.storage_bytes", "storage is full")]
    [InlineData("ai_assistant", "AI assistance")]
    [InlineData("ai_credits", "AI credits")]
    [InlineData("integrations.microsoft_todo", "Microsoft To Do")]
    [InlineData("workspace_access", "server restricts")]
    [InlineData("max_example", "server restricts")]
    public async Task IndependentServer_DoesNotDisplayHostedAdviceFromAnOlderServer(string feature, string expected)
    {
        using var scope = Services(true, new Denial(feature));
        var client = scope.GetRequiredService<KanbanApiClient>();
        var error = await Assert.ThrowsAsync<KanbanApiException>(() => client.SaveWorkspaceAsync(new() { Name = "Field notes" }));
        Assert.Equal(HttpStatusCode.PaymentRequired, error.StatusCode);
        Assert.Equal(feature, error.Feature);
        Assert.Equal("limited", error.BillingState);
        Assert.Contains(expected, error.Message);
        AssertNeutral(error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WorkspaceCreateAndRestore_ReturnQuotaWithoutLosingTheFeature(bool server)
    {
        using var scope = Services(server, new Denial("max_workspaces"));
        var remote = new RemoteWorkspaceServices(scope.GetRequiredService<KanbanApiClient>());
        foreach (var result in new[] { remote.SaveWorkspace(new() { Name = "Field notes" }), remote.RestoreWorkspace(23) })
        {
            Assert.False(result.Success);
            Assert.Equal("max_workspaces", result.ErrorCode);
            Assert.NotNull(result.ErrorMessage);
            if (server) AssertNeutral(result.ErrorMessage);
            else Assert.Equal(Denial.HostedDetail, result.ErrorMessage);
        }
    }

    [Theory]
    [InlineData(true, HttpStatusCode.PaymentRequired, "attachments_not_included")]
    [InlineData(false, HttpStatusCode.PaymentRequired, "attachments_not_included")]
    [InlineData(true, HttpStatusCode.Conflict, "quota_exceeded")]
    public async Task AttachmentDenial_PreservesStatusAndCode(bool server, HttpStatusCode status, string code)
    {
        using var scope = Services(server, new Denial(null, status, code, "Upload unavailable."));
        var client = scope.GetRequiredService<KanbanApiClient>();
        var error = await Assert.ThrowsAsync<KanbanApiException>(() =>
            client.StartAttachmentUploadAsync(5, 7, new() { FileName = "map.txt", ContentType = "text/plain" }));
        Assert.Equal(status, error.StatusCode);
        Assert.Equal(code, error.Code);
        if (server)
        {
            AssertNeutral(error.Message);
            Assert.Contains(code == "quota_exceeded" ? "storage is full" : "attachments", error.Message);
        }
        else Assert.Contains("Subscribe to the Personal plan", error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SignInAndEnvironmentDenialsRemainAuthoritative(bool server)
    {
        using var signin = Services(server, new Denial("max_boards", HttpStatusCode.Unauthorized));
        var remote = new RemoteWorkspaceServices(signin.GetRequiredService<KanbanApiClient>());
        Assert.Throws<CloudWorkspaceSignInRequiredException>(() => remote.SaveWorkspace(new()));
        using var denied = Services(server, new Denial("max_boards", HttpStatusCode.Forbidden, CloudEnvironmentAccessDeniedException.ErrorCode));
        remote = new RemoteWorkspaceServices(denied.GetRequiredService<KanbanApiClient>());
        Assert.Throws<CloudEnvironmentAccessDeniedException>(() => remote.RestoreWorkspace(9));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ImportGuidance_DoesNotChangeCapacityOrAttachmentDecisions(bool hosted)
    {
        var snapshot = ClientBillingSnapshot.LocalOpen() with
        {
            IsCloudStatus = true,
            State = ClientBillingState.Active,
            MaxWorkspaces = 1,
            MaxBoards = 2,
            MaxTasks = 8,
            Entitlements = new("example", "7", "free", "active", new Dictionary<string, object?>
            {
                ["max_lists"] = 2, ["max_list_items"] = 5, ["attachments.enabled"] = false
            })
        };
        var fits = new LocalCloudMigrationAnalysis { WorkspaceCount = 1, BoardCount = 2, TaskCount = 8, ListCount = 2, ListItemCount = 5 };
        Assert.Null(CloudMigrationPreflight.GetBlockReason(fits, snapshot, hosted));
        var exceeds = new LocalCloudMigrationAnalysis
        {
            WorkspaceCount = 2, BoardCount = 3, TaskCount = 9, ListCount = 3, ListItemCount = 6, AttachmentCount = 2
        };
        var reason = CloudMigrationPreflight.GetBlockReason(exceeds, snapshot, hosted);
        Assert.NotNull(reason);
        foreach (var field in new[] { "workspaces", "boards", "tasks total", "lists", "list items", "attachments" })
            Assert.Contains(field, reason);
        if (hosted) Assert.Contains("Choose a plan", reason);
        else
        {
            AssertNeutral(reason);
            Assert.Contains("server administrator", reason);
        }
    }

    [Theory]
    [InlineData("max_workspaces", "You have reached your workspace limit. Your current plan allows up to 12 workspaces.")]
    [InlineData("max_boards", "Studio Plus allows up to 25 boards.")]
    [InlineData("max_tasks", "This import would exceed your task limit. Your current plan allows up to 8,500 tasks.")]
    [InlineData("attachments.storage_bytes", "Studio Plus includes 10 GB of storage.")]
    public async Task IndependentServer_KeepsTheReportedLimitAndCustomLabel(string feature, string detail)
    {
        using var scope = Services(true, new Denial(feature, detail: detail));
        var client = scope.GetRequiredService<KanbanApiClient>();
        var error = await Assert.ThrowsAsync<KanbanApiException>(() => client.SaveWorkspaceAsync(new()));
        Assert.Equal(detail, error.Message);
    }

    [Fact]
    public void BillingDisabled_RespectsExplicitServerCapsWithoutInventingMissingOnes()
    {
        var open = ClientBillingSnapshot.LocalOpen() with
        {
            IsCloudStatus = true, State = ClientBillingState.CloudOpen, MaxWorkspaces = 1,
            Entitlements = new("example", "7", null, "disabled", new Dictionary<string, object?> { ["attachments.enabled"] = false })
        };
        var analysis = new LocalCloudMigrationAnalysis { WorkspaceCount = 2, AttachmentCount = 1 };
        var reason = CloudMigrationPreflight.GetBlockReason(analysis, open, showHostedPlans: true);
        Assert.NotNull(reason);
        Assert.Contains("workspaces", reason);
        Assert.Contains("Uploads are unavailable", reason);
        AssertNeutral(reason);
        Assert.Null(CloudMigrationPreflight.GetBlockReason(analysis, open with { MaxWorkspaces = null, Entitlements = null }));
        Assert.NotNull(CloudMigrationPreflight.GetBlockReason(analysis, open with { HasWorkspaceAccess = false }));
    }

    [Theory]
    [InlineData("max_boards", "higher limits")]
    [InlineData("max_tasks", "higher limits")]
    [InlineData("max_lists", "unlimited lists")]
    [InlineData("max_list_items", "unlimited list items")]
    public async Task ManagedServer_RetainsOneHostedNextStep(string feature, string advice)
    {
        using var scope = Services(false, new Denial(feature, detail: "You've reached your limit."));
        var client = scope.GetRequiredService<KanbanApiClient>();
        var error = await Assert.ThrowsAsync<KanbanApiException>(() => client.SaveWorkspaceAsync(new()));
        Assert.Equal($"You've reached your limit. Subscribe to the Personal plan for {advice}.", error.Message);
    }

    private static void AssertNeutral(string message)
    {
        foreach (var phrase in new[] { "Free Cloud", "Personal", "subscribe", "upgrade", "choose a plan", "buy " })
            Assert.DoesNotContain(phrase, message, StringComparison.OrdinalIgnoreCase);
    }

    private static ServiceProvider Services(bool server, Denial response)
    {
        var session = DispatchProxy.Create<IBackendSessionService, Session>();
        ((Session)(object)session).Server = server;
        var services = new ServiceCollection();
        services.AddSingleton(session);
        services.AddKanbanApiClient(options => options.BaseUrl = "https://example.invalid/");
        services.ConfigureHttpClientDefaults(builder => builder.ConfigurePrimaryHttpMessageHandler(() => response));
        return services.BuildServiceProvider();
    }

    private class Session : DispatchProxy
    {
        public bool Server { get; set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method?.Name == "get_UsesServerSignIn" ? Server : throw new InvalidOperationException();
    }

    private sealed class Denial(string? feature, HttpStatusCode status = HttpStatusCode.PaymentRequired,
        string? code = null, string detail = Denial.HostedDetail) : HttpMessageHandler
    {
        public const string HostedDetail = "Free Cloud includes 1 workspace. Subscribe to the Personal plan for higher limits.";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = JsonContent.Create(new { detail, feature, code, billingState = "limited" })
            });
    }
}
