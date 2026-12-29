using System;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.Ai;

public sealed partial class AiWorkspaceContextProvider
{
    public bool UsesCloudContextPaging => dataMode?.IsCloudMode == true;

    public async Task<PageDto<BoardSummaryDto>> ReadContextOptionsAsync(int workspaceId, string query, PageRequest page,
        ClientBillingAccountContext account, CancellationToken cancellationToken,
        int? anchorBoardId = null, int? beforeBoardId = null)
    {
        VerifyRemoteContextOwner(workspaceId, account, cancellationToken);
        if (apiClient is null || tokens is null) throw new InvalidOperationException("Cloud context is not configured.");
        var token = await tokens.GetAccessTokenAsync(cancellationToken);
        VerifyRemoteContextOwner(workspaceId, account, cancellationToken);
        if (string.IsNullOrWhiteSpace(token)) throw new UnauthorizedAccessException("Sign in to load board context choices.");
        var capability = await apiClient.GetPagingCapabilitiesAsync(cancellationToken, token);
        VerifyRemoteContextOwner(workspaceId, account, cancellationToken);
        if (capability is not { Version: 1 } || !capability.Collections.Contains("boards")
            || !capability.Collections.Contains("board-anchors") || !capability.Collections.Contains("board-before-anchors"))
            throw new InvalidOperationException("This backend does not support context-choice paging.");
        var result = await apiClient.GetBoardsPageAsync(workspaceId, page, false, cancellationToken, token,
            new DiscoveryPageFilters { Query = query, Archive = "active" },
            anchorBoardId: anchorBoardId, beforeBoardId: beforeBoardId);
        VerifyRemoteContextOwner(workspaceId, account, cancellationToken);
        if (result.Items.Any(board => board.WorkspaceId != workspaceId)
            || result.IsAnchoredWindow != (anchorBoardId.HasValue || beforeBoardId.HasValue))
            throw new InvalidDataException("Board context did not match the requested workspace and seek.");
        return result;
    }
}
