using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed partial class RemoteBoardReadService : IClientTaskTagSelectionReader
{
    public async Task<IReadOnlyList<TaskTagDto>> ReadLegacyTagsAsync(int workspaceId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        _ = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        throw new InvalidOperationException("Cloud tag metadata requires the paged collection contract.");
    }

    public async Task<IReadOnlyList<TaskTagDto>> ReadSelectedTagsAsync(int workspaceId, IReadOnlyList<string> names,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);

        if (names.Count == 0)
        {
            VerifyPageOwner(workspaceId, account, cancellationToken);
            return [];
        }
        var capabilities = await ReadPageCapabilitiesAsync(workspaceId, account, token, cancellationToken);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (capabilities is not { Version: 1 } || !System.Linq.Enumerable.Contains(capabilities.Collections, "tags"))
        {
            throw new InvalidOperationException("The backend does not support complete selected tag colors.");
        }

        var result = await SelectedTagBatchReader.ReadAsync(names, workspaceId, async (selected, cancellation) =>
        {
            VerifyPageOwner(workspaceId, account, cancellation);
            var response = await apiClient.GetTagSelectionAsync(workspaceId, selected, cancellation, token);
            VerifyPageOwner(workspaceId, account, cancellation);
            return response;
        }, cancellationToken);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        return result;
    }
}
