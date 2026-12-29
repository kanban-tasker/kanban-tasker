using System.Globalization;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Application.Agenda;

internal static class ScheduleTimeZone
{
    internal static TimeZoneInfo? Resolve(string? id)
    {
        if (id is null) return null;
        if (string.IsNullOrWhiteSpace(id) || id.Length > 128) throw Invalid();
        id = id.Trim();
        // Browsers can report an ISO offset, and Java can prefix the same offset with GMT.
        var offsetId = id.StartsWith("GMT", StringComparison.Ordinal) || id.StartsWith("UTC", StringComparison.Ordinal)
            ? id.AsSpan(3) : id.AsSpan();
        if (offsetId.Length == 6 && offsetId[0] is '+' or '-' && offsetId[3] == ':')
        {
            if (!TimeSpan.TryParseExact(offsetId[1..], @"hh\:mm", CultureInfo.InvariantCulture, out var offset)
                || offset > TimeSpan.FromHours(14))
                throw Invalid();

            if (offset == TimeSpan.Zero) return TimeZoneInfo.Utc;
            if (offsetId[0] == '-') offset = -offset;
            var canonicalId = offsetId.ToString();
            return TimeZoneInfo.CreateCustomTimeZone(canonicalId, offset, canonicalId, canonicalId);
        }

        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { throw Invalid(); }
        catch (InvalidTimeZoneException) { throw Invalid(); }
    }

    internal static DateTimeOffset AtLocal(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // Match calendar day summaries: advance across a gap and use the earlier
        // instant in an overlap. Never use the server's local time zone.
        for (var minute = 0; minute <= 1440; minute++)
        {
            if (!zone.IsInvalidTime(local))
            {
                var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
                var instant = new DateTimeOffset(local, offset);
                // Some platform rules do not mark an entire skipped date invalid.
                // Only accept a local time that round-trips through the actual zone.
                if (TimeZoneInfo.ConvertTime(instant, zone).DateTime == local) return instant;
            }
            if (minute < 1440) local = local.AddMinutes(1);
        }
        throw Invalid();
    }

    private static CollectionPageException Invalid() => new("paging_request_invalid", "The calendar time zone is invalid.");
}
