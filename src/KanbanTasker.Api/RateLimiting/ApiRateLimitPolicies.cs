namespace KanbanTasker.Api.RateLimiting;

public static class ApiRateLimitPolicies
{
    public const string AiAvailability = "ai-availability";
    public const string CollectionRead = "collection-read";
    public const string CapabilityRead = "capability-read";
    public const string WorkspaceDiscovery = "workspace-discovery";
    public const string AuthSession = "auth-session";
    public const string SessionRefresh = "session-refresh";
    public const string BillingCheckout = "billing-checkout";
    public const string BillingRefresh = "billing-refresh";
    public const string BillingCatalog = "billing-catalog";
    public const string BillingAppleResolution = "billing-apple-resolution";
    public const string AttachmentUploadStart = "attachment-upload-start";
    public const string PushRegistration = "push-registration";
    public const string BillingEvents = "billing-events";
}
