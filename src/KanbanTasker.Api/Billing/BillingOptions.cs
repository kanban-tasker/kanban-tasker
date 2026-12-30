namespace KanbanTasker.Api.Billing;

public sealed class BillingOptions
{
    public bool Enabled { get; set; }
    public CatalogPolicy? Catalog { get; set; }
    internal IndependentAttachmentPolicy? IndependentAttachments { get; set; }
    public string? ProductCode { get; set; }

    // Only Managed can have a catalog policy. Its product is never operator-selectable.
    private const string ManagedProduct = "kanban_tasker";
    internal string? BoundProduct => Catalog is null ? ProductCode : ManagedProduct;

    internal bool HasValidProductBinding(bool receiveEvents)
    {
        if (!Enabled) return !receiveEvents && ProductCode is null;
        if (Catalog is not null) return ProductCode is null or ManagedProduct;
        if (ProductCode is null) return !receiveEvents;
        return ProductCode.Length is >= 2 and <= 120 &&
            ProductCode.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_');
    }

    public string ReturnEnvironment { get; set; } = string.Empty;
    public Dictionary<string, string[]> ReturnDestinations { get; set; } = new();
    public string[] ApprovedReturnDestinations => ReturnDestinations.GetValueOrDefault(ReturnEnvironment) ?? [];

    public string BaseUrl { get; set; } = string.Empty;

    public string AuthProvider { get; set; } = "local";

    public bool RefreshServiceTokenAhead { get; set; } = true;

    public string? TokenUrl { get; set; }

    public string ClientId { get; set; } = string.Empty;

    public string ClientSecret { get; set; } = string.Empty;

    public string Scope { get; set; } =
        "billing.plans.read billing.checkout.create billing.portal.create billing.status.read billing.entitlements.read billing.usage.read billing.usage.write";

    public string? EntraTenantId { get; set; }

    public TimeSpan PlanCacheTtl { get; set; } = TimeSpan.FromMinutes(1);

    public TimeSpan StatusCacheTtl { get; set; } = TimeSpan.FromMinutes(1);

    public TimeSpan EntitlementCacheTtl { get; set; } = TimeSpan.FromMinutes(1);

    public TimeSpan UsageSummaryCacheTtl { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(12);

    public int MaximumConcurrentRequests { get; set; } = 64;

    public int MaximumConcurrentDiagnostics { get; set; } = 2;

    public int MaximumResponseBytes { get; set; } = 4 * 1024 * 1024;

    public TimeSpan SlowRequestThreshold { get; set; } = TimeSpan.FromSeconds(2);
}

// Operator-owned compatibility contract. Self-managed catalogs without this
// contract must provide explicit workspace access and their own limit values.
public sealed class CatalogPolicy
{
    public string PaidPlanCode { get; set; } = "";
    public long MinimumAttachmentBytes { get; set; }
    public int MonthlyCredits { get; set; }
    public int FreeWorkspaces { get; set; }
    public int FreeBoards { get; set; }
    public int FreeTasks { get; set; }
    public int FreeLists { get; set; }
    public int FreeListItems { get; set; }

    public bool IsValid() => !string.IsNullOrWhiteSpace(PaidPlanCode)
        && PaidPlanCode == PaidPlanCode.Trim() && !PaidPlanCode.Equals("free", StringComparison.OrdinalIgnoreCase)
        && MinimumAttachmentBytes > 0 && MonthlyCredits > 0
        && FreeWorkspaces > 0 && FreeBoards > 0 && FreeTasks > 0 && FreeLists > 0 && FreeListItems > 0;
}
