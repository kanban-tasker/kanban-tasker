namespace KanbanTasker.Presentation.Models;

/// <summary>Matches the API's floating-date convention without changing stored instants.</summary>
public static class TaskDatePresentation
{
    public static DateTimeOffset? ResolveLocalDateAndTime(DateTimeOffset? date, TimeSpan time, TimeZoneInfo? timeZone = null)
    {
        if (date is null) return null;
        if (time < TimeSpan.Zero || time >= TimeSpan.FromDays(1))
            throw new ArgumentException("Choose a valid time between 00:00 and 23:59.", nameof(time));
        if (!TryResolveLocalTime(date.Value.Date.Add(time), timeZone ?? TimeZoneInfo.Local, out var resolved, out var error))
            throw new ArgumentException(error, nameof(time));
        return resolved;
    }

    public static bool IsDateOnly(DateTimeOffset? dueAt, DateTimeOffset? startAt, DateTimeOffset? endAt) =>
        dueAt is { } due && startAt is null && endAt is null && due.UtcDateTime.TimeOfDay == TimeSpan.Zero;

    public static DateTimeOffset? ForEditor(DateTimeOffset? dueAt, DateTimeOffset? startAt,
        DateTimeOffset? endAt, TimeZoneInfo? timeZone = null) =>
        IsDateOnly(dueAt, startAt, endAt) ? dueAt?.ToUniversalTime() : LocalInstant(dueAt, timeZone);

    public static DateTimeOffset? LocalInstant(DateTimeOffset? value, TimeZoneInfo? timeZone = null) =>
        value is { } instant ? TimeZoneInfo.ConvertTime(instant, timeZone ?? TimeZoneInfo.Local) : null;

    // CalendarDatePicker renders an instant in the device zone. Carry the already
    // projected civil day at local noon so UTC midnight and DST cannot shift it.
    // Only the calendar fields of this value belong in an edit.
    public static DateTimeOffset? PickerDate(DateTimeOffset? projected, TimeZoneInfo? timeZone = null)
    {
        if (projected is null) return null;
        var noon = projected.Value.Date.AddHours(12);
        return new DateTimeOffset(noon, (timeZone ?? TimeZoneInfo.Local).GetUtcOffset(noon));
    }

    public static DateTimeOffset FloatingDateWithTime(DateTimeOffset date, TimeSpan time, TimeZoneInfo? timeZone = null)
    {
        var floating = date.UtcDateTime;
        var civil = new DateTime(floating.Year, floating.Month, floating.Day,
            time.Hours, time.Minutes, time.Seconds, DateTimeKind.Unspecified);
        if (!TryResolveLocalTime(civil, timeZone ?? TimeZoneInfo.Local, out var resolved, out var error))
            throw new ArgumentException(error, nameof(time));
        return resolved;
    }

    public static bool TryResolveLocalTime(DateTime civilTime, TimeZoneInfo timeZone,
        out DateTimeOffset resolved, out string error)
    {
        var civil = DateTime.SpecifyKind(civilTime, DateTimeKind.Unspecified);
        resolved = default;
        error = timeZone.IsInvalidTime(civil)
            ? "This local time does not exist because the clocks move forward. Choose another time."
            : timeZone.IsAmbiguousTime(civil)
                ? "This local time occurs twice because the clocks move back. Choose an unambiguous time."
                : string.Empty;
        if (error.Length != 0) return false;
        resolved = new(civil, timeZone.GetUtcOffset(civil));
        return true;
    }

    public static string TimeText(DateTimeOffset? dueAt, DateTimeOffset? startAt,
        DateTimeOffset? endAt, TimeZoneInfo? timeZone = null) => IsDateOnly(dueAt, startAt, endAt)
        ? string.Empty : LocalInstant(dueAt, timeZone)?.ToString("HH:mm") ?? string.Empty;

    public static string Format(DateTimeOffset? dueAt, DateTimeOffset? startAt,
        DateTimeOffset? endAt, string dateFormat, string timedFormat, TimeZoneInfo? timeZone = null) =>
        ForEditor(dueAt, startAt, endAt, timeZone)?.ToString(IsDateOnly(dueAt, startAt, endAt)
            ? dateFormat : timedFormat) ?? string.Empty;

    public static string FormatFriendlyInstant(DateTimeOffset dueAt, DateTimeOffset now, TimeZoneInfo? timeZone = null)
    {
        var localDue = LocalInstant(dueAt, timeZone)!.Value;
        var today = LocalInstant(now, timeZone)!.Value.Date;
        var label = localDue.Date == today ? "Today"
            : localDue.Date == today.AddDays(1) ? "Tomorrow"
            : localDue.Date < today ? "Past due" : localDue.ToString("MMM d");
        return $"{label}, {localDue: h:mm tt}";
    }
}
