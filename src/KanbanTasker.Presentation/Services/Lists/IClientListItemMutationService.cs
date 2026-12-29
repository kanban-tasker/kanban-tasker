using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

/// <summary>Dispatches list mutations with a captured account and workspace, never ambient ownership.</summary>
public interface IClientListItemMutationService
{
    Task<ListTaskDestination?> ReadFirstTaskDestinationAsync(int workspaceId,
        ClientBillingAccountContext account, CancellationToken cancellationToken);

    Task<TaskDto> CopyItemToTaskAsync(int workspaceId, int listId, int itemId, ListTaskDestination destination,
        ClientBillingAccountContext account, CancellationToken cancellationToken);

    Task<TaskListItemDto> SaveItemAsync(int workspaceId, int listId, TaskListItemDto draft,
        ClientBillingAccountContext account, CancellationToken cancellationToken);

    Task<TaskListItemDto> ToggleItemAsync(int workspaceId, int listId, int itemId, bool completed,
        ClientBillingAccountContext account, CancellationToken cancellationToken);

    Task ArchiveItemAsync(int workspaceId, int listId, int itemId,
        ClientBillingAccountContext account, CancellationToken cancellationToken);

    Task ArchiveListAsync(int workspaceId, int listId,
        ClientBillingAccountContext account, CancellationToken cancellationToken);
}

public sealed record ListTaskDestination(int BoardId, string? ColumnName);
