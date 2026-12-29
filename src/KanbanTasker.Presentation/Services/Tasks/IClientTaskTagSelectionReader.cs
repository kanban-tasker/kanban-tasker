using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public interface IClientTaskTagSelectionReader
{
    Task<IReadOnlyList<TaskTagDto>> ReadLegacyTagsAsync(int workspaceId,
        CancellationToken cancellationToken, ClientBillingAccountContext account);

    Task<IReadOnlyList<TaskTagDto>> ReadSelectedTagsAsync(int workspaceId, IReadOnlyList<string> names,
        CancellationToken cancellationToken, ClientBillingAccountContext account);
}
