namespace KanbanTasker.Api.RateLimiting;

public sealed class ApiRateLimitOptions
{
    public RateLimitBucketOptions AiAvailability { get; set; } = new()
    {
        PermitLimit = 60,
        WindowSeconds = 60,
        QueueLimit = 0
    };

    public RateLimitBucketOptions AuthenticatedGlobal { get; set; } = new()
    {
        PermitLimit = 2400,
        WindowSeconds = 60,
        QueueLimit = 0
    };

    public RateLimitBucketOptions CapabilityRead { get; set; } = new()
    {
        PermitLimit = 20,
        WindowSeconds = 60,
        QueueLimit = 0
    };

    public RateLimitBucketOptions WorkspaceDiscovery { get; set; } = new()
    {
        PermitLimit = 20,
        WindowSeconds = 60,
        QueueLimit = 0
    };

    public RateLimitBucketOptions CollectionRead { get; set; } = new()
    {
        PermitLimit = 1200,
        WindowSeconds = 60,
        QueueLimit = 0
    };

    public RateLimitBucketOptions AuthSession { get; set; } = new()
    {
        PermitLimit = 10,
        WindowSeconds = 60,
        QueueLimit = 0
    };

    public RateLimitBucketOptions SessionRefresh { get; set; } = new()
    {
        PermitLimit = 30,
        WindowSeconds = 60,
        QueueLimit = 0
    };

    public RateLimitBucketOptions BillingCheckout { get; set; } = new()
    {
        PermitLimit = 5,
        WindowSeconds = 60,
        QueueLimit = 0
    };

    public RateLimitBucketOptions BillingRefresh { get; set; } = new()
    {
        PermitLimit = 30,
        WindowSeconds = 60,
        QueueLimit = 0
    };

    // Catalog reads must not consume permits needed to verify account access.
    public RateLimitBucketOptions BillingCatalog { get; set; } = new()
    {
        PermitLimit = 10,
        WindowSeconds = 60,
        QueueLimit = 0
    };

    // Existing installations may have tightened BillingCatalog for both stores.
    public RateLimitBucketOverrides BillingAppleResolution { get; set; } = new();

    public RateLimitBucketOptions AttachmentUploadStart { get; set; } = new()
    {
        PermitLimit = 20,
        WindowSeconds = 60,
        QueueLimit = 0
    };

    public RateLimitBucketOptions PushRegistration { get; set; } = new()
    {
        PermitLimit = 10,
        WindowSeconds = 60,
        QueueLimit = 0
    };

    public RateLimitBucketOptions BillingEvents { get; set; } = new()
    {
        PermitLimit = 60,
        WindowSeconds = 60,
        QueueLimit = 0
    };
}

public sealed class RateLimitBucketOptions
{
    public int PermitLimit { get; set; }
    public int WindowSeconds { get; set; }
    public int QueueLimit { get; set; }
}

public sealed class RateLimitBucketOverrides
{
    public int? PermitLimit { get; set; }
    public int? WindowSeconds { get; set; }
    public int? QueueLimit { get; set; }

    internal RateLimitBucketOptions Resolve(RateLimitBucketOptions defaults) => new()
    {
        PermitLimit = PermitLimit ?? defaults.PermitLimit,
        WindowSeconds = WindowSeconds ?? defaults.WindowSeconds,
        QueueLimit = QueueLimit ?? defaults.QueueLimit
    };
}
