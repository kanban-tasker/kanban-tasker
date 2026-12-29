namespace KanbanTasker.DataAccess.Entities;

/// <summary>Fences connect attempts even before an account has a provider connection.</summary>
public sealed class MicrosoftTodoConnectionStateEntity
{
    public int UserProfileId { get; set; }
    public Guid Generation { get; set; }
}
