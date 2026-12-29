using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.DataMode;

/// <summary>Short-lived editor/read ownership; workspace away-and-back invalidates the session.</summary>
public sealed class RemoteTagCatalogSession : IClientTagCatalogSession
{
    private readonly KanbanApiClient api;
    private readonly IBackendSessionService account;
    private readonly IApiAccessTokenProvider tokens;
    private readonly IWorkspaceSelectionService workspace;
    private readonly IWorkspaceDataModeService mode;
    private readonly int accountId;
    private readonly long authenticationGeneration;
    private readonly int? selectedWorkspaceId;
    private bool invalidated;
    private bool supportsTagAnchors;

    public RemoteTagCatalogSession(KanbanApiClient api, IBackendSessionService account, IApiAccessTokenProvider tokens,
        IWorkspaceSelectionService workspace, IWorkspaceDataModeService mode, int workspaceId)
    {
        this.api = api;
        this.account = account;
        this.tokens = tokens;
        this.workspace = workspace;
        this.mode = mode;
        WorkspaceId = workspaceId;

        if (workspaceId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(workspaceId));
        }

        selectedWorkspaceId = workspace.CurrentWorkspaceId;
        accountId = account.GetRememberedUser()?.Id ?? throw new UnauthorizedAccessException("Sign in to load cloud tags.");
        authenticationGeneration = account.AuthenticationGeneration;
        Verify(CancellationToken.None);
        workspace.SelectedWorkspaceChanged += Invalidate;
        mode.ModeChanged += Invalidate;
    }

    public int WorkspaceId { get; }
    public bool IsCurrent
    {
        get
        {
            if (invalidated || !mode.IsCloudMode || workspace.CurrentWorkspaceId != selectedWorkspaceId)
            {
                return false;
            }

            try { account.CommitAccountState(accountId, authenticationGeneration, () => { }); return true; }
            catch (OperationCanceledException) { return false; }
        }
    }

    public async Task<bool> SupportsPagingAsync(CancellationToken cancellationToken)
    {
        var token = await TokenAsync(cancellationToken);
        var capability = await api.GetPagingCapabilitiesAsync(cancellationToken, token);
        Verify(cancellationToken);

        if (capability is not { Version: 1 } || !capability.Collections.Contains("tags"))
        {
            throw new InvalidOperationException("This backend does not support complete tag paging.");
        }

        supportsTagAnchors = capability.Collections.Contains("tag-catalog-anchors");
        return true;
    }

    public async Task<PageDto<TaskTagDto>> ReadPageAsync(string query, PageRequest page, CancellationToken cancellationToken,
        int? anchorTagId = null, int? beforeTagId = null)
    {
        if ((anchorTagId.HasValue || beforeTagId.HasValue) && !supportsTagAnchors)
        {
            throw new InvalidOperationException("This backend does not support reversible tag windows.");
        }

        var token = await TokenAsync(cancellationToken);
        var result = await api.GetTagsPageAsync(WorkspaceId, query, page, cancellationToken, token, anchorTagId, beforeTagId);
        Verify(cancellationToken);

        if (result.Items.Any(tag => tag.WorkspaceId != WorkspaceId))
        {
            throw new InvalidOperationException("Tags belong to another workspace.");
        }

        if ((anchorTagId.HasValue || beforeTagId.HasValue) && !result.IsAnchoredWindow)
        {
            throw new InvalidOperationException("The tag seek response did not preserve the requested position.");
        }

        return result;
    }

    public async Task<TagSelectionDto> ReadSelectionAsync(string names, CancellationToken cancellationToken)
    {
        var token = await TokenAsync(cancellationToken);
        var result = await api.GetTagSelectionAsync(WorkspaceId, names, cancellationToken, token);
        Verify(cancellationToken);

        if (result.Items.Any(item => item.Selected is { } tag && tag.WorkspaceId != WorkspaceId))
        {
            throw new InvalidOperationException("Selected tags belong to another workspace.");
        }

        return result;
    }

    public async Task<TaskTagDto> SaveAsync(TaskTagDto tag, CancellationToken cancellationToken)
    {
        if (tag.WorkspaceId is int owner && owner != WorkspaceId)
        {
            throw new InvalidOperationException("The tag belongs to another workspace.");
        }

        var token = await TokenAsync(cancellationToken);
        var result = await api.SaveTagAsync(WorkspaceId, tag, cancellationToken, token);
        Verify(cancellationToken);

        if (result.Id <= 0 || string.IsNullOrWhiteSpace(result.Name)
            || result.WorkspaceId != WorkspaceId || tag.Id > 0 && result.Id != tag.Id)
            throw new InvalidOperationException("Saved tag identity does not match the request.");
        return result;
    }

    public async Task DeleteAsync(int tagId, CancellationToken cancellationToken)
    {
        var token = await TokenAsync(cancellationToken);
        await api.DeleteTagAsync(WorkspaceId, tagId, removeFromTasks: true, cancellationToken, token);
        Verify(cancellationToken);
    }

    private async Task<string> TokenAsync(CancellationToken cancellationToken)
    {
        Verify(cancellationToken);

        var token = await tokens.GetAccessTokenAsync(cancellationToken);
        Verify(cancellationToken);

        return string.IsNullOrWhiteSpace(token) ? throw new UnauthorizedAccessException("Sign in to load cloud tags.") : token;
    }

    private void Verify(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsCurrent)
        {
            throw new OperationCanceledException("The tag account or workspace changed.");
        }

    }

    private void Invalidate(object? sender, EventArgs args) => invalidated = true;

    public void Dispose()
    {
        invalidated = true;
        workspace.SelectedWorkspaceChanged -= Invalidate;
        mode.ModeChanged -= Invalidate;
    }
}
