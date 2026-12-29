using KanbanTasker.Shared.Enums;

namespace KanbanTasker.WinUI.Models;

public sealed class SchedulerViewOption
{
    public SchedulerViewOption(string label, ScheduleViewMode value)
    {
        Label = label;
        Value = value;
    }

    public string Label { get; }
    public ScheduleViewMode Value { get; }
}
