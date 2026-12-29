namespace KanbanTasker.DataAccess.Entities;

/// <summary>Durable invalidation identity; never a balance or entitlement authority.</summary>
public sealed class BillingCacheGenerationEntity
{
    public int UserProfileId { get; set; }

    public Guid Generation { get; set; }

    public Guid UsageGeneration { get; set; }
}
