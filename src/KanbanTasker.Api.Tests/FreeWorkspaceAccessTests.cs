using System.Text.Json;
using KanbanTasker.Api.Billing;
using KanbanTasker.Application.Billing;
using Xunit;

namespace KanbanTasker.Api.Tests;

public sealed class FreeWorkspaceAccessTests
{
    private static readonly CatalogPolicy Fixture = new()
    {
        PaidPlanCode = "example_plus", MinimumAttachmentBytes = 4096, MonthlyCredits = 12,
        FreeWorkspaces = 1, FreeBoards = 2, FreeTasks = 7, FreeLists = 4, FreeListItems = 8
    };

    [Fact]
    public void Independent_catalog_does_not_inherit_hosted_defaults()
    {
        var source = new BillingEntitlements("example", "1", "free", "active", new Dictionary<string, object?>());
        var result = RemoteBillingGateway.NormalizeEntitlements(source, null);
        Assert.False(result.GetBoolean("workspace_access"));
        Assert.Null(result.GetNumber("max_workspaces"));
        Assert.Throws<BillingGatewayException>(() => RemoteBillingGateway.NormalizeEntitlements(
            source with { PlanCode = Fixture.PaidPlanCode }, Fixture));
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("{\"workspace_access\":true}", true)]
    [InlineData("{\"workspace_access\":false}", false)]
    [InlineData("{\"workspace_access\":null}", false)]
    [InlineData("{\"workspace_access\":\"true\"}", false)]
    public void Free_defaults_apply_only_to_omitted_access(string json, bool expected)
    {
        var features = JsonSerializer.Deserialize<Dictionary<string, object?>>(json)!;
        var original = new BillingEntitlements("example_boards", "1", "free", "active", features);
        var normalized = RemoteBillingGateway.NormalizeEntitlements(original, Fixture);
        Assert.Equal(expected, normalized.GetBoolean("workspace_access"));
        Assert.Equal(1, normalized.GetNumber("max_workspaces"));
        Assert.False(normalized.GetBoolean("attachments.enabled"));
        Assert.False(features.ContainsKey("max_workspaces"));
    }

    [Fact]
    public void Paid_revocation_cannot_fall_back_to_free_defaults()
    {
        var original = new BillingEntitlements("example_boards", "1", Fixture.PaidPlanCode, "revoked",
            new Dictionary<string, object?> { ["workspace_access"] = false });
        var normalized = RemoteBillingGateway.NormalizeEntitlements(original, Fixture);
        Assert.False(normalized.GetBoolean("workspace_access"));
        Assert.Null(normalized.GetNumber("max_workspaces"));
    }
}
