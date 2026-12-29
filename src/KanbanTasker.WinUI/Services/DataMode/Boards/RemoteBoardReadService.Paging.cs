using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed partial class RemoteBoardReadService
{
    private readonly SemaphoreSlim _capabilityReadGate = new(1);
    private readonly TimeProvider _capabilityClock = timeProvider ?? TimeProvider.System;
    private CapabilityObservation? _capabilityObservation;

    private sealed record CapabilityObservation(int WorkspaceId, ClientBillingAccountContext Owner,
        PagingCapabilitiesDto Value, DateTimeOffset ExpiresAt);

    private async Task<PagingCapabilitiesDto?> ReadPageCapabilitiesAsync(int workspaceId,
        ClientBillingAccountContext account, string token, CancellationToken cancellationToken)
    {
        // One bounded deployment observation, not authorization or a cached token.
        // Every caller still verifies its current owner and authorizes its data read.
        VerifyPageOwner(workspaceId, account, cancellationToken);
        await _capabilityReadGate.WaitAsync(cancellationToken);
        try
        {
            VerifyPageOwner(workspaceId, account, cancellationToken);
            var observed = _capabilityObservation;

            if (observed is not null && observed.WorkspaceId == workspaceId && observed.Owner == account
                && observed.ExpiresAt > _capabilityClock.GetUtcNow()) return observed.Value;
            _capabilityObservation = null;
            // This observer owns the workspace/generation lifetime. A second cache must not
            // extend that lifetime or admit a reply fetched for the previous owner.
            var capability = await apiClient.GetPagingCapabilitiesAsync(cancellationToken, token, forceRefresh: true);
            VerifyPageOwner(workspaceId, account, cancellationToken);
            if (capability is { Version: 1 })
                _capabilityObservation = new(workspaceId, account,
                    capability with { Collections = capability.Collections.ToArray() },
                    _capabilityClock.GetUtcNow().AddMinutes(1));
            return capability;
        }
        finally { _capabilityReadGate.Release(); }
    }

    public async Task<PageDto<BoardSummaryDto>> ReadBoardsPageAsync(int workspaceId, PageRequest page,
        DiscoveryPageFilters filters, CancellationToken cancellationToken, ClientBillingAccountContext account,
        int? anchorBoardId = null, int? beforeBoardId = null)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var capability = await ReadPageCapabilitiesAsync(workspaceId, account, token, cancellationToken);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        RequireBoardPaging(capability);
        if (anchorBoardId is not null && !capability.Collections.Contains("board-anchors"))
        {
            throw new InvalidOperationException("This backend does not support the required board scroll preservation contract.");
        }

        if (!capability.Collections.Contains("board-before-anchors"))
        {
            throw new InvalidOperationException("This backend does not support the required reversible board catalog.");
        }

        var result = await apiClient.GetBoardsPageAsync(workspaceId, page, includeArchived: true,
            cancellationToken: cancellationToken, accountAccessToken: token, filters: filters,
            anchorBoardId: anchorBoardId, beforeBoardId: beforeBoardId);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (result.IsAnchoredWindow != (anchorBoardId is not null || beforeBoardId is not null))
        {
            throw new InvalidOperationException("The board window did not match the request.");
        }

        return result;
    }

    public async Task<BoardMetadataDto> ReadBoardMetadataAsync(int workspaceId, int boardId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var capability = await ReadPageCapabilitiesAsync(workspaceId, account, token, cancellationToken);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        RequireBoardPaging(capability);
        var result = await apiClient.GetBoardMetadataAsync(workspaceId, boardId, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        return result;
    }

    private static void RequireBoardPaging([System.Diagnostics.CodeAnalysis.NotNull] PagingCapabilitiesDto? capability)
    {
        if (capability is not { Version: 1 } || !capability.Collections.Contains("boards"))
        {
            throw new InvalidOperationException("This backend does not support the required board paging contract.");
        }

    }

    public async Task<PageDto<TaskActivityEntryDto>> ReadActivityPageAsync(int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account, int? anchorActivityId = null,
        int? beforeActivityId = null)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var capability = await ReadPageCapabilitiesAsync(workspaceId, account, token, cancellationToken);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (anchorActivityId is not null) RequireChildAnchorCapability(capability, "task-activity-anchors");
        if (beforeActivityId is not null) RequireChildAnchorCapability(capability, "task-activity-before-anchors");
        if (capability is not { Version: 1 } || !capability.Collections.Contains("task-activity"))
        {
            throw new InvalidOperationException("This backend does not support task activity paging.");
        }

        var result = await apiClient.GetTaskActivityPageAsync(workspaceId, taskId, page, cancellationToken, token, anchorActivityId, beforeActivityId);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        RequireChildAnchorWindow(result, anchorActivityId ?? beforeActivityId);
        if (result.Items.Any(entry => entry.TaskId != taskId))
        {
            throw new InvalidOperationException("The activity history does not match this task.");
        }

        return result;
    }

    private async Task<string> GetPageTokenAsync(int workspaceId, ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        VerifyPageOwner(workspaceId, account, cancellationToken);
        var token = tokenProvider is null ? null : await tokenProvider.GetAccessTokenAsync(cancellationToken);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        return string.IsNullOrWhiteSpace(token) ? throw new UnauthorizedAccessException("Sign in to load boards.") : token;
    }

    private void VerifyPageOwner(int workspaceId, ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (workspaceId != workspaceContext.CurrentWorkspaceId || account.AccountId is not int id || backendSession is null)
        {
            throw new OperationCanceledException("The board account or workspace changed.");
        }

        backendSession.CommitAccountState(id, account.AuthenticationGeneration, () => { });
    }
}
