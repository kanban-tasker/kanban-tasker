using System.Text.Json.Serialization;

namespace KanbanTasker.Shared.Enums;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScheduleViewMode
{
    Day,
    Week,
    WorkWeek,
    Month
}
