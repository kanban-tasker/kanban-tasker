namespace KanbanTasker.DataAccess.Entities;

/// <summary>Read-cache bypass for a possibly unfinished remote mutation; never financial authority.</summary>
public sealed class BillingCacheMutationEntity
{
    public Guid Id { get; set; }
    public int UserProfileId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public int ReceiptProtocolVersion { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
