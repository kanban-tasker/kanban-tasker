namespace KanbanTasker.Api.BillingEvents;

public sealed class BillingEventsOptions
{
    public bool Enabled { get; set; }
    public string AuthMode { get; set; } = "Hmac";
    public HmacOptions Hmac { get; set; } = new();
    public EntraOptions Entra { get; set; } = new();
    public int TimestampSkewSeconds { get; set; } = 300;

    public sealed class HmacOptions
    {
        public string Secret { get; set; } = string.Empty;
    }

    public sealed class EntraOptions
    {
        public string TenantId { get; set; } = string.Empty;
        public string[] ValidAudiences { get; set; } = [];
        public string Audience { get; set; } = string.Empty;
        public string RequiredRole { get; set; } = "billing.events.publish";
    }
}
