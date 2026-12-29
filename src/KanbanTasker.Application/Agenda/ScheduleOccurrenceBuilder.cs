using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;

namespace KanbanTasker.Application.Agenda;

public static class ScheduleOccurrenceBuilder
{
    public static ScheduleAgendaDto Build(IReadOnlyList<AgendaTaskDto> tasks, AgendaQuery query) =>
        new ScheduleOccurrenceExpansion(ScheduleTimeZone.Resolve(query.TimeZoneId)).Build(tasks, query);
}

internal sealed class ScheduleOccurrenceExpansion(TimeZoneInfo? zone)
{
    private const int DefaultDurationMinutes = 30;
    private readonly record struct RecurrenceCursor(DateTime Nominal, DateTimeOffset Start, int AnchorDay);

    public ScheduleAgendaDto Build(IReadOnlyList<AgendaTaskDto> tasks, AgendaQuery query)
    {
        var from = Display(query.From ?? StartOfDay(query.Date ?? DateTimeOffset.Now));
        var to = Display(query.To ?? AddDays(from, 7));
        if (to <= from)
        {
            to = AddDays(from, 1);
        }

        var occurrences = tasks
            .Where(task => ShouldIncludeTask(task, query))
            .SelectMany(task => BuildTaskOccurrences(task, query.DisplayMode, from, to))
            .Where(occurrence => occurrence.IntersectsWindow(from, to))
            .OrderBy(occurrence => occurrence.StartsAt)
            .ThenBy(occurrence => TaskPriorityPolicy.Rank(occurrence.Priority))
            .ThenBy(occurrence => occurrence.WorkspaceName)
            .ThenBy(occurrence => occurrence.BoardName)
            .ThenBy(occurrence => occurrence.Title)
            .ToList();

        return new ScheduleAgendaDto
        {
            From = from,
            To = to,
            Occurrences = occurrences
        };
    }

    private static bool ShouldIncludeTask(AgendaTaskDto task, AgendaQuery query)
    {
        if (!query.IncludeArchived && task.IsArchived)
        {
            return false;
        }

        if (query.ExcludeCompleted && task.FinishedAt != null)
        {
            return false;
        }

        if (query.BoardId is { } boardId && boardId > 0 && task.BoardId != boardId)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(query.ColumnName)
            && !query.ColumnName.Equals("All", StringComparison.OrdinalIgnoreCase)
            && !Safe(task.ColumnName).Equals(query.ColumnName, StringComparison.OrdinalIgnoreCase)
            && !Safe(task.Category).Equals(query.ColumnName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(query.Priority)
            && !query.Priority.Equals("All", StringComparison.OrdinalIgnoreCase)
            && !PriorityValue(task).Equals(query.Priority, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(query.Tag)
            && !SplitTags(task.Tags).Any(tag => tag.Equals(query.Tag.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(query.Query))
        {
            var text = query.Query.Trim();
            return Safe(task.Title).Contains(text, StringComparison.OrdinalIgnoreCase)
                || Safe(task.Description).Contains(text, StringComparison.OrdinalIgnoreCase)
                || Safe(task.BoardName).Contains(text, StringComparison.OrdinalIgnoreCase)
                || Safe(task.WorkspaceName).Contains(text, StringComparison.OrdinalIgnoreCase)
                || Safe(task.ColumnName).Contains(text, StringComparison.OrdinalIgnoreCase)
                || Safe(task.Tags).Contains(text, StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    private IEnumerable<ScheduleOccurrenceDto> BuildTaskOccurrences(
        AgendaTaskDto task,
        ScheduleDisplayMode displayMode,
        DateTimeOffset from,
        DateTimeOffset to)
    {
        var dueCivilDate = zone is null ? null : ScheduleTaskDisplayMapper.DateOnlyDueDate(task);
        if (zone is not null) task = ScheduleTaskDisplayMapper.ToDisplayTimeZone(task, zone);
        if (displayMode == ScheduleDisplayMode.All)
        {
            return BuildUnifiedOccurrences(task, from, to, dueCivilDate);
        }

        return BuildModeOccurrences(task, displayMode, from, to, dueCivilDate);
    }

    private IEnumerable<ScheduleOccurrenceDto> BuildModeOccurrences(
        AgendaTaskDto task,
        ScheduleDisplayMode displayMode,
        DateTimeOffset from,
        DateTimeOffset to, DateTime? dueCivilDate)
    {
        if (displayMode is ScheduleDisplayMode.DueTasks or ScheduleDisplayMode.All)
        {
            foreach (var occurrence in BuildDueOccurrences(task, from, to, dueCivilDate))
            {
                yield return occurrence;
            }
        }

        if (displayMode is ScheduleDisplayMode.Starts or ScheduleDisplayMode.All)
        {
            foreach (var occurrence in BuildStartOccurrences(task, from, to))
            {
                yield return occurrence;
            }
        }

        if (displayMode is ScheduleDisplayMode.WorkBlocks or ScheduleDisplayMode.All)
        {
            foreach (var occurrence in BuildWorkBlockOccurrences(task, from, to))
            {
                yield return occurrence;
            }
        }
    }

    private IEnumerable<ScheduleOccurrenceDto> BuildUnifiedOccurrences(AgendaTaskDto task, DateTimeOffset from, DateTimeOffset to, DateTime? dueCivilDate)
    {
        var workBlocks = BuildWorkBlockOccurrences(task, from, to).ToList();
        foreach (var occurrence in workBlocks)
        {
            yield return occurrence;
        }

        var starts = workBlocks.Count == 0
            ? BuildStartOccurrences(task, from, to).ToList()
            : [];
        foreach (var occurrence in starts)
        {
            yield return occurrence;
        }

        foreach (var due in BuildDueOccurrences(task, from, to, dueCivilDate))
        {
            if (workBlocks.Any(work => IsDueCoveredByWorkBlock(due, work))
                || starts.Any(start => start.StartsAt == due.StartsAt))
            {
                continue;
            }

            yield return due;
        }
    }

    private static bool IsDueCoveredByWorkBlock(ScheduleOccurrenceDto due, ScheduleOccurrenceDto work) =>
        due.TaskId == work.TaskId
        && due.StartsAt >= work.StartsAt
        && due.StartsAt <= work.EndsAt;

    private IEnumerable<ScheduleOccurrenceDto> BuildDueOccurrences(AgendaTaskDto task, DateTimeOffset from, DateTimeOffset to, DateTime? dueCivilDate)
    {
        if (task.DueAt is not { } dueAt)
        {
            yield break;
        }

        foreach (var instance in ExpandStarts(task, dueAt, from, to, dueCivilDate))
        {
            var start = instance.Start;
            var isAllDay = instance.Nominal.TimeOfDay == TimeSpan.Zero && IsDayStart(start) && task.StartAt == null && task.EndAt == null;
            yield return CreateOccurrence(
                task,
                ScheduleOccurrenceKind.Due,
                start,
                isAllDay ? NextDayStart(start) : Display(start.AddMinutes(DefaultDurationMinutes)),
                isAllDay,
                start != dueAt,
                taskStartAt: ShiftRelatedTime(task, task.StartAt, dueAt, instance),
                taskDueAt: start,
                taskEndAt: ShiftRelatedTime(task, task.EndAt, dueAt, instance));
        }
    }

    private IEnumerable<ScheduleOccurrenceDto> BuildStartOccurrences(AgendaTaskDto task, DateTimeOffset from, DateTimeOffset to)
    {
        if (task.StartAt is not { } startAt)
        {
            yield break;
        }

        foreach (var instance in ExpandStarts(task, startAt, from, to))
        {
            var start = instance.Start;
            var isAllDay = instance.Nominal.TimeOfDay == TimeSpan.Zero && IsDayStart(start) && task.EndAt == null;
            yield return CreateOccurrence(
                task,
                ScheduleOccurrenceKind.Start,
                start,
                isAllDay ? NextDayStart(start) : Display(start.AddMinutes(DefaultDurationMinutes)),
                isAllDay,
                start != startAt,
                taskStartAt: start,
                taskDueAt: ShiftRelatedTime(task, task.DueAt, startAt, instance),
                taskEndAt: ShiftRelatedTime(task, task.EndAt, startAt, instance));
        }
    }

    private IEnumerable<ScheduleOccurrenceDto> BuildWorkBlockOccurrences(AgendaTaskDto task, DateTimeOffset from, DateTimeOffset to)
    {
        if (task.StartAt is not { } startAt || task.EndAt is not { } endAt)
        {
            yield break;
        }

        var duration = endAt > startAt
            ? endAt - startAt
            : TimeSpan.FromMinutes(DefaultDurationMinutes);
        // Classify the series once. A DST shift can move a timed occurrence onto a day boundary.
        var isAllDay = CoversWholeCivilDays(startAt, endAt);

        foreach (var instance in ExpandWorkStarts(task, startAt, duration, from, to))
        {
            var start = instance.Start;
            var end = WorkEnd(task, startAt, instance, duration);
            var instanceDueAt = ShiftRelatedTime(task, task.DueAt, startAt, instance);
            if (isAllDay)
            {
                var rangeStart = Max(StartOfDay(start), StartOfDay(from));
                var rangeEnd = Min(DayBoundaryAtOrAfter(end), DayBoundaryAtOrAfter(to));
                if (rangeEnd <= rangeStart)
                {
                    continue;
                }

                yield return CreateOccurrence(
                    task,
                    ScheduleOccurrenceKind.WorkBlock,
                    rangeStart,
                    rangeEnd,
                    isAllDay: true,
                    start != startAt,
                    taskStartAt: start,
                    taskDueAt: instanceDueAt,
                    taskEndAt: end);
                continue;
            }

            yield return CreateOccurrence(
                task,
                ScheduleOccurrenceKind.WorkBlock,
                start,
                end,
                isAllDay: false,
                start != startAt,
                taskStartAt: start,
                taskDueAt: instanceDueAt,
                taskEndAt: end);
        }
    }

    private IEnumerable<RecurrenceCursor> ExpandWorkStarts(
        AgendaTaskDto task,
        DateTimeOffset anchor,
        TimeSpan duration,
        DateTimeOffset from,
        DateTimeOffset to)
    {
        var interval = Math.Max(1, task.RecurrenceInterval);
        var seed = AnchorCursor(anchor, NominalTime(task, anchor));
        if (task.RecurrenceKind is not ("Daily" or "Weekly" or "Monthly"))
        {
            if (anchor < to && WorkEnd(task, anchor, seed, duration) > from)
            {
                yield return seed;
            }

            yield break;
        }

        var cursor = MoveWorkCursorNearRange(task, seed, task.RecurrenceKind, interval, duration, from);
        var guard = 0;
        while (cursor.Start < to && guard++ < 2048)
        {
            if (HasCivilDate(cursor) && WorkEnd(task, anchor, cursor, duration) > from)
            {
                yield return cursor;
            }

            cursor = AddInterval(cursor, task.RecurrenceKind, interval, anchor);
        }
    }

    private DateTimeOffset WorkEnd(AgendaTaskDto task, DateTimeOffset anchor, RecurrenceCursor instance, TimeSpan duration)
    {
        var shifted = task.EndAt > anchor ? ShiftRelatedTime(task, task.EndAt, anchor, instance) : null;
        // An interval spanning the repeated hour can have a zero/negative wall-clock
        // length despite a positive elapsed duration. Do not lose later instances.
        return shifted > instance.Start ? shifted.Value : Display(instance.Start.Add(duration));
    }

    private DateTimeOffset? ShiftRelatedTime(AgendaTaskDto task, DateTimeOffset? value, DateTimeOffset originalAnchor, RecurrenceCursor instance)
    {
        if (value is null) return null;
        var instanceAnchor = instance.Start;
        if (zone is null) return instanceAnchor + (value.Value - originalAnchor);
        if (instanceAnchor == originalAnchor) return Display(value.Value);
        // Resolve each related wall-clock boundary on its own civil date. A start
        // advanced through a gap must not also move an otherwise valid end/due time.
        var civilDays = (instance.Nominal.Date - originalAnchor.Date).Days;
        var boundary = Display(value.Value);
        var local = NominalTime(task, boundary).AddDays(civilDays);
        return ScheduleTimeZone.AtLocal(local, zone);
    }

    private IEnumerable<RecurrenceCursor> ExpandStarts(
        AgendaTaskDto task,
        DateTimeOffset anchor,
        DateTimeOffset from,
        DateTimeOffset to, DateTime? dueCivilDate = null)
    {
        var interval = Math.Max(1, task.RecurrenceInterval);
        var seed = AnchorCursor(anchor, dueCivilDate ?? NominalTime(task, anchor));
        if (task.RecurrenceKind is not ("Daily" or "Weekly" or "Monthly"))
        {
            if (HasCivilDate(seed) && anchor >= from && anchor < to)
            {
                yield return seed;
            }

            yield break;
        }

        var cursor = MoveCursorNearRange(seed, task.RecurrenceKind, interval, from);
        var guard = 0;
        while (cursor.Start < to && guard++ < 2048)
        {
            if (HasCivilDate(cursor) && cursor.Start >= from)
            {
                yield return cursor;
            }

            cursor = AddInterval(cursor, task.RecurrenceKind, interval, anchor);
        }
    }

    private RecurrenceCursor MoveCursorNearRange(
        RecurrenceCursor seed,
        string recurrenceKind,
        int interval,
        DateTimeOffset from)
    {
        var anchor = seed.Start;
        var cursor = seed;
        while (AddInterval(cursor, recurrenceKind, interval, anchor).Start <= from)
        {
            cursor = AddInterval(cursor, recurrenceKind, interval, anchor);
        }

        return cursor;
    }

    private RecurrenceCursor MoveWorkCursorNearRange(
        AgendaTaskDto task,
        RecurrenceCursor seed,
        string recurrenceKind,
        int interval,
        TimeSpan duration,
        DateTimeOffset from)
    {
        var anchor = seed.Start;
        var cursor = seed;
        while (WorkEnd(task, anchor, AddInterval(cursor, recurrenceKind, interval, anchor), duration) <= from)
        {
            cursor = AddInterval(cursor, recurrenceKind, interval, anchor);
        }

        return cursor;
    }

    private static RecurrenceCursor AnchorCursor(DateTimeOffset anchor, DateTime nominal) => new(nominal, anchor, nominal.Day);

    // A wholly skipped civil date has no occurrence. Keep advancing the nominal
    // calendar independently so later weekly/monthly instances cannot drift.
    private static bool HasCivilDate(RecurrenceCursor cursor) => cursor.Start.Date == cursor.Nominal.Date;

    private RecurrenceCursor AddInterval(RecurrenceCursor value, string recurrenceKind, int interval, DateTimeOffset anchor)
    {
        var nominal = recurrenceKind switch
        {
            "Daily" => value.Nominal.AddDays(interval),
            "Weekly" => value.Nominal.AddDays(7 * interval),
            "Monthly" => AddMonthsClamped(value.Nominal, interval, value.AnchorDay),
            _ => value.Nominal
        };
        return new(nominal, zone is null ? new DateTimeOffset(nominal, anchor.Offset) : ScheduleTimeZone.AtLocal(nominal, zone), value.AnchorDay);
    }

    private static DateTime AddMonthsClamped(DateTime value, int months, int anchorDay)
    {
        var target = value.AddMonths(months);
        var day = Math.Min(anchorDay, DateTime.DaysInMonth(target.Year, target.Month));
        var local = new DateTime(target.Year, target.Month, day).Add(value.TimeOfDay);
        return local;
    }

    private static ScheduleOccurrenceDto CreateOccurrence(
        AgendaTaskDto task,
        ScheduleOccurrenceKind kind,
        DateTimeOffset startsAt,
        DateTimeOffset endsAt,
        bool isAllDay,
        bool isRecurringInstance,
        DateTimeOffset? taskStartAt = null,
        DateTimeOffset? taskDueAt = null,
        DateTimeOffset? taskEndAt = null)
    {
        if (endsAt <= startsAt)
        {
            endsAt = startsAt.AddMinutes(DefaultDurationMinutes);
        }

        var priority = PriorityValue(task);
        return new ScheduleOccurrenceDto
        {
            Id = BuildOccurrenceId(task.Id, kind, startsAt),
            TaskId = task.Id,
            BoardId = task.BoardId,
            WorkspaceId = task.WorkspaceId,
            Title = string.IsNullOrWhiteSpace(task.Title) ? "Untitled task" : task.Title,
            DescriptionPreview = BuildPreview(task.Description),
            WorkspaceName = Safe(task.WorkspaceName),
            BoardName = Safe(task.BoardName),
            ColumnName = string.IsNullOrWhiteSpace(task.ColumnName) ? Safe(task.Category) : task.ColumnName,
            Tags = Safe(task.Tags),
            Priority = priority,
            ColorKey = priority,
            Kind = kind,
            StartsAt = startsAt,
            EndsAt = endsAt,
            TaskStartAt = taskStartAt ?? task.StartAt,
            TaskDueAt = taskDueAt ?? task.DueAt,
            TaskEndAt = taskEndAt ?? task.EndAt,
            IsAllDay = isAllDay,
            IsCompleted = task.FinishedAt != null,
            IsArchived = task.IsArchived,
            IsOverdue = task.FinishedAt == null && endsAt < DateTimeOffset.Now,
            IsRecurring = isRecurringInstance || task.RecurrenceKind is "Daily" or "Weekly" or "Monthly",
            RecurrenceKind = string.IsNullOrWhiteSpace(task.RecurrenceKind) ? "None" : task.RecurrenceKind,
            RecurrenceInterval = Math.Max(1, task.RecurrenceInterval),
            SourceTaskId = task.RecurrenceSourceTaskId
        };
    }

    private static string BuildOccurrenceId(int taskId, ScheduleOccurrenceKind kind, DateTimeOffset startsAt) =>
        $"task-{taskId}-{kind.ToString().ToLowerInvariant()}-{startsAt.UtcDateTime:yyyyMMddHHmmss}";

    private static string BuildPreview(string value)
    {
        var text = Safe(value).ReplaceLineEndings(" ").Trim();
        return text.Length <= 140 ? text : text[..140];
    }

    private static IEnumerable<string> SplitTags(string tags) =>
        Safe(tags).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string PriorityValue(TaskDto task) =>
        string.IsNullOrWhiteSpace(task.ColorKey) ? "None" : task.ColorKey;

    private static string Safe(string? value) => value ?? string.Empty;

    private bool IsDayStart(DateTimeOffset value) => value == StartOfDay(value);

    private bool CoversWholeCivilDays(DateTimeOffset start, DateTimeOffset end) =>
        start.Date < end.Date && IsDayStart(start) && IsDayStart(end);

    private DateTimeOffset Display(DateTimeOffset value) => zone is null ? value : TimeZoneInfo.ConvertTime(value, zone);

    private DateTime NominalTime(AgendaTaskDto task, DateTimeOffset value)
    {
        // A whole-day interval can begin or end at 01:00 when midnight is skipped.
        // An explicitly timed shift starting at that same instant keeps its wall time.
        if (zone is not null && value.TimeOfDay != TimeSpan.Zero &&
            task.StartAt is { } start && task.EndAt is { } end &&
            (value == start || value == end) && CoversWholeCivilDays(start, end))
            return value.Date;

        return value.DateTime;
    }

    private DateTimeOffset AddDays(DateTimeOffset value, int days) => zone is null
        ? value.AddDays(days) : ScheduleTimeZone.AtLocal(Display(value).DateTime.AddDays(days), zone);

    private DateTimeOffset StartOfDay(DateTimeOffset value) => zone is null
        ? new(value.Year, value.Month, value.Day, 0, 0, 0, value.Offset)
        : ScheduleTimeZone.AtLocal(Display(value).Date, zone);

    private DateTimeOffset NextDayStart(DateTimeOffset value) => zone is null
        ? StartOfDay(value).AddDays(1) : ScheduleTimeZone.AtLocal(Display(value).Date.AddDays(1), zone);

    private DateTimeOffset DayBoundaryAtOrAfter(DateTimeOffset value)
    {
        var dayStart = StartOfDay(value);
        return value == dayStart ? dayStart : NextDayStart(dayStart);
    }

    private static DateTimeOffset Max(DateTimeOffset left, DateTimeOffset right) =>
        left >= right ? left : right;

    private static DateTimeOffset Min(DateTimeOffset left, DateTimeOffset right) =>
        left <= right ? left : right;
}
