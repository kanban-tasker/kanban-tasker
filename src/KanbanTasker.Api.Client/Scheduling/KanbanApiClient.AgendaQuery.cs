using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    private static string BuildAgendaQuery(AgendaQuery query, bool includeTimeZone = false)
    {
        var stableContext = query.TodayMode == KanbanTasker.Shared.Enums.AgendaTodayMode.Home ||
            query.Profile == KanbanTasker.Shared.Enums.AgendaTaskProfile.ScheduledWidget;
        return BuildQuery(new Dictionary<string, object?>
        {
            ["scope"] = query.Scope.ToString().ToLowerInvariant(),
            ["workspaceId"] = query.WorkspaceId,
            ["boardId"] = query.BoardId,
            ["date"] = query.Date,
            ["from"] = query.From,
            ["to"] = query.To,
            ["query"] = query.Query,
            ["priority"] = query.Priority,
            ["columnName"] = query.ColumnName,
            ["tag"] = query.Tag,
            ["displayMode"] = query.DisplayMode.ToString(),
            ["includeArchived"] = query.IncludeArchived,
            ["excludeCompleted"] = query.ExcludeCompleted,
            ["todayMode"] = query.TodayMode == KanbanTasker.Shared.Enums.AgendaTodayMode.Home ? "home" : null,
            ["profile"] = query.Profile == KanbanTasker.Shared.Enums.AgendaTaskProfile.ScheduledWidget ? "scheduledWidget" : null,
            ["asOf"] = stableContext ? query.AsOf : null,
            ["timeZoneId"] = stableContext || includeTimeZone ? query.TimeZoneId : null,
            ["collectionVersion"] = stableContext ? query.CollectionVersion : null
        });
    }
}
