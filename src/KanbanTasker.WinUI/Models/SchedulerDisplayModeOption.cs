using KanbanTasker.Shared.Enums;

namespace KanbanTasker.WinUI.Models;

public sealed class SchedulerDisplayModeOption
{
    public SchedulerDisplayModeOption(string label, ScheduleDisplayMode value)
    {
        Label = label;
        Value = value;
    }

    public string Label { get; }

    public ScheduleDisplayMode Value { get; }
}
