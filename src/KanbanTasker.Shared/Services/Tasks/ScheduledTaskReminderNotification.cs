namespace KanbanTasker.Shared.Services;

public sealed record ScheduledTaskReminderNotification(
    string Tag,
    string Title,
    string Message,
    DateTimeOffset DeliveryTime,
    int? WorkspaceId,
    int BoardId,
    int TaskId);
