using System.ComponentModel;
using System.Text.Json.Serialization;

namespace KanbanTasker.Mcp.Contracts;

public sealed record CreateTaskRequest(
    string OperationKey,
    int WorkspaceId,
    int BoardId,
    string Column,
    string Title,
    string Description = "",
    DateTimeOffset? StartAt = null,
    DateTimeOffset? DueAt = null,
    DateTimeOffset? EndAt = null,
    int ReminderOffsetMinutes = -1);

public sealed record UpdateTaskRequest(string OperationKey, int WorkspaceId, int TaskId,
    string ExpectedVersion, TaskChanges Changes);

public sealed record CompleteTaskRequest(string OperationKey, int WorkspaceId, int TaskId, string ExpectedVersion);

public sealed record MoveTaskRequest(string OperationKey, int WorkspaceId, int TaskId, string ExpectedVersion,
    int BoardId, string Column, int? BeforeTaskId = null, int? AfterTaskId = null);

public sealed record TaskWriteResult(int TaskId, string Version, bool Replayed, string AppUrl);

public sealed record OperationStatusResult(string Status, int? TaskId, string? Version, string? AppUrl);

/// <summary>Setter presence distinguishes an omitted field from explicitly clearing it.</summary>
public sealed class TaskChanges
{
    private string? title;
    private string? description;
    private DateTimeOffset? startAt;
    private DateTimeOffset? dueAt;
    private DateTimeOffset? endAt;
    private int reminderOffsetMinutes;

    [Description("New non-empty title. Omit to retain the current title; null is invalid.")]
    public string? Title
    {
        get => title;
        init
        {
            title = value;
            HasTitle = true;
        }
    }

    [Description("New description. Omit to retain it; null clears it.")]
    public string? Description
    {
        get => description;
        init
        {
            description = value;
            HasDescription = true;
        }
    }

    [Description("Start timestamp with offset. Omit to retain it; null clears it.")]
    public DateTimeOffset? StartAt
    {
        get => startAt;
        init
        {
            startAt = value;
            HasStartAt = true;
        }
    }

    [Description("Due timestamp with offset. Omit to retain it; null clears it.")]
    public DateTimeOffset? DueAt
    {
        get => dueAt;
        init
        {
            dueAt = value;
            HasDueAt = true;
        }
    }

    [Description("End timestamp with offset. Omit to retain it; null clears it.")]
    public DateTimeOffset? EndAt
    {
        get => endAt;
        init
        {
            endAt = value;
            HasEndAt = true;
        }
    }

    [Description("Minutes before due time, from 0 to 525600; -1 disables reminders. Omit to retain it.")]
    public int ReminderOffsetMinutes
    {
        get => reminderOffsetMinutes;
        init
        {
            reminderOffsetMinutes = value;
            HasReminderOffsetMinutes = true;
        }
    }

    [JsonIgnore] public bool HasTitle { get; private set; }
    [JsonIgnore] public bool HasDescription { get; private set; }
    [JsonIgnore] public bool HasStartAt { get; private set; }
    [JsonIgnore] public bool HasDueAt { get; private set; }
    [JsonIgnore] public bool HasEndAt { get; private set; }
    [JsonIgnore] public bool HasReminderOffsetMinutes { get; private set; }
}
