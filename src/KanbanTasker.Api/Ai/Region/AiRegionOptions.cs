namespace KanbanTasker.Api.Ai.Region;

public sealed class AiRegionOptions
{
    public const string SectionName = "AiRegion";

    public string Mode { get; set; } = "GeoIP";

    public string CountryCode { get; set; } = string.Empty;

    public string DatabasePath { get; set; } = string.Empty;

    public string StorageBlobUri { get; set; } = string.Empty;

    // Explicit operator attestation after ingress testing; not an allow/bypass switch.
    public bool IngressVerified { get; set; }

    public int MaximumDatabaseAgeDays { get; set; } = 7;
}
