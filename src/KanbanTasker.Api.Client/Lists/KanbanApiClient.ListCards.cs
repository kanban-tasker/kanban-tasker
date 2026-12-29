using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public Task<PageDto<TaskListSummaryDto>> GetListCardsPageAsync(
        int workspaceId,
        TaskListItemSearchOptions filters,
        PageRequest page,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null,
        int? anchorListId = null,
        int? beforeListId = null)
    {
        var query = ListItemPageFilters(filters);
        query["anchorListId"] = anchorListId;
        query["beforeListId"] = beforeListId;

        return GetPageAsync<TaskListSummaryDto>($"api/v1/workspaces/{workspaceId}/list-cards", page,
            query, cancellationToken, accountAccessToken);
    }

    private static Dictionary<string, object?> ListItemPageFilters(TaskListItemSearchOptions filters) =>
        new()
        {
            ["query"] = filters.Query,
            ["includeCompleted"] = filters.IncludeCompleted,
            ["includeArchived"] = filters.IncludeArchived,
            ["from"] = filters.From?.ToString("O"),
            ["to"] = filters.To?.ToString("O"),
            ["dueTodayFrom"] = filters.DueTodayFrom?.ToString("O"),
            ["dueTodayTo"] = filters.DueTodayTo?.ToString("O"),
            ["completion"] = filters.Completion?.ToString(),
            ["duePresence"] = filters.DuePresence == TaskListItemDuePresence.Any ? null : filters.DuePresence.ToString(),
            ["exclusiveBefore"] = filters.ExclusiveBefore?.ToString("O"),
            ["order"] = filters.Order == TaskListItemPageOrder.Manual ? null : filters.Order.ToString(),
            ["searchScope"] = filters.SearchScope == TaskListItemSearchScope.All ? null : filters.SearchScope.ToString()
        };
}
