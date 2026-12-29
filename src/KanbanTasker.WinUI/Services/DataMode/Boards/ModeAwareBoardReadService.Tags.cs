using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed partial class ModeAwareBoardReadService : IClientTaskTagSelectionReader
{
    public async Task<IReadOnlyList<TaskTagDto>> ReadLegacyTagsAsync(int workspaceId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.ReadLegacyTagsAsync(workspaceId, cancellationToken, account);
        RequireCloud();
        return result;
    }

    public async Task<IReadOnlyList<TaskTagDto>> ReadSelectedTagsAsync(int workspaceId, IReadOnlyList<string> names,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        RequireCloud();
        var result = await cloud.ReadSelectedTagsAsync(workspaceId, names, cancellationToken, account);
        RequireCloud();
        return result;
    }
}
