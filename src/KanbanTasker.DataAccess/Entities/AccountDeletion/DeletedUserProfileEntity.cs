namespace KanbanTasker.DataAccess.Entities;

public sealed class DeletedUserProfileEntity
{
    public int Id { get; set; }
    public int UserProfileId { get; set; }
    public DateTimeOffset DeletedAt { get; set; } = DateTimeOffset.UtcNow;
    public string Reason { get; set; } = string.Empty;
    public int SoleMemberWorkspaceCount { get; set; }
    public int SharedWorkspaceCount { get; set; }
    public int BoardCount { get; set; }
    public int TaskCount { get; set; }
    public int ListCount { get; set; }
    public string BillingProvider { get; set; } = string.Empty;
    public string BillingSubscriptionStatus { get; set; } = string.Empty;
    public int WarningCount { get; set; }
    public ICollection<DeletedUserProfileWarningEntity> Warnings { get; } = [];
}
