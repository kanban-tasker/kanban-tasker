using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

internal static class TagDisplayHydration
{
    internal static PageDto<T> Apply<T>(PageDto<T> page)
    {
        if (page.TagDisplay is not { } display)
        {
            return page;
        }

        var byName = Index(display);
        var workspaceIds = display.Select(entry => entry.WorkspaceId).Distinct().ToArray();
        var workspaceId = workspaceIds.Length == 1 ? workspaceIds[0] : 0;

        foreach (var row in page.Items)
        {
            switch (row)
            {
                case TaskSummaryDto task:
                    task.TagDisplay = Select(byName, workspaceId, task.Tags);
                    break;
                case AgendaTaskDto task:
                    task.TagDisplay = Select(byName, task.WorkspaceId, task.Tags);
                    break;
                case AgendaListItemDto item:
                    item.TagDisplay = Select(byName, item.WorkspaceId, item.Tags);
                    break;
                case TaskListItemDto item:
                    item.TagDisplay = Select(byName, workspaceId, item.Tags);
                    break;
                case TaskDto task:
                    task.TagDisplay = Select(byName, workspaceId, task.Tags);
                    break;
                case ScheduleOccurrenceDto occurrence:
                    occurrence.TagDisplay = Select(byName, occurrence.WorkspaceId, occurrence.Tags);
                    break;
            }
        }

        return page;
    }

    private static Dictionary<(int, string), TagDisplayDto> Index(IReadOnlyList<TagDisplayDto> display)
    {
        var result = new Dictionary<(int, string), TagDisplayDto>();

        foreach (var entry in display)
        {
            if (entry.WorkspaceId <= 0 || string.IsNullOrWhiteSpace(entry.RawName) ||
                string.IsNullOrWhiteSpace(entry.Name) || entry.TagId is <= 0 ||
                !result.TryAdd((entry.WorkspaceId, entry.RawName), entry))
            {
                throw new InvalidDataException("The tag display response contains an invalid or duplicate reference.");
            }
        }

        return result;
    }

    private static IReadOnlyList<TagDisplayDto> Select(
        IReadOnlyDictionary<(int, string), TagDisplayDto> display, int workspaceId, string tags)
    {
        var names = tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToArray();

        return names.Select(name => display.TryGetValue((workspaceId, name), out var entry)
            ? entry
            : throw new InvalidDataException("The tag display response does not match its rows."))
            .ToArray();
    }
}
