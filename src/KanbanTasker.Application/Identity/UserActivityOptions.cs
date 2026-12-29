namespace KanbanTasker.Application.Identity;

public sealed class UserActivityOptions
{
    public TimeSpan LastSeenUpdateInterval { get; set; } = TimeSpan.FromMinutes(10);
}
