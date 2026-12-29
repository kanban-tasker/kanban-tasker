namespace KanbanTasker.Shared.Dto;

/// <summary>Request-scoped regional availability, independent of plan and credit entitlement.</summary>
public sealed record AiAvailabilityDto(bool Available, string? Reason, string PolicyVersion)
{
    public const string Unsupported = "ai_region_unsupported";
    public const string Unverified = "ai_region_unverified";
    public const string Unavailable = "ai_region_check_unavailable";
}
