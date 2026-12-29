using KanbanTasker.Shared.Dto;
using System;
using System.Collections.Generic;

namespace KanbanTasker.WinUI.Controls.Scheduler;

public sealed class ScheduleVisualOccurrence
{
    public required ScheduleOccurrenceDto Occurrence { get; init; }
    public required DateOnly Day { get; init; }
    public double Top { get; init; }
    public double Height { get; init; }
    public double DisplayTop { get; init; }
    public double DisplayHeight { get; init; }
    public double LeftPercent { get; init; }
    public double WidthPercent { get; init; }
    public int Lane { get; init; }
    public int LaneCount { get; init; }
    public bool IsPacked { get; init; }
    public int StackIndex { get; init; }
    public int StackCount { get; init; }
    public int StackRowIndex { get; init; }
    public int StackRowCount { get; init; }
}

public sealed class ScheduleTimeScale
{
    public required IReadOnlyList<ScheduleTimeSegment> Segments { get; init; }
    public required IReadOnlyList<ScheduleTimeTick> Ticks { get; init; }
    public double TotalHeight { get; init; }
}

public sealed class ScheduleTimeSegment
{
    public int StartMinute { get; init; }
    public int EndMinute { get; init; }
    public double Top { get; init; }
    public double Height { get; init; }
}

public sealed class ScheduleTimeTick
{
    public int Minute { get; init; }
    public double Top { get; init; }
    public required string Label { get; init; }
    public bool IsMinor { get; init; }
}
