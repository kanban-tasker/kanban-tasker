using System.Text.Json.Serialization;

namespace KanbanTasker.Shared.Enums;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScheduleDisplayMode
{
    DueTasks,
    Starts,
    WorkBlocks,
    All
}
