using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using KanbanTasker.Presentation.Services;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed partial class RemoteBoardReadService : IClientTaskActivityMutationSession
{
    public async Task<TaskActivityEntryDto> SaveOwnedActivityAsync(int workspaceId, TaskActivityEntryDto entry,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var taskId = entry.TaskId;
        var activityId = entry.Id;
        var body = entry.Body;
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var result = activityId == 0
            ? await apiClient.AddActivityAsync(workspaceId, taskId, new() { Body = body }, cancellationToken, token)
            : await apiClient.UpdateActivityAsync(workspaceId, taskId, activityId, new() { Body = body }, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (result is null || result.TaskId != taskId || result.Id <= 0 || activityId > 0 && result.Id != activityId)
        {
            throw new InvalidOperationException("The saved activity does not match the request.");
        }

        return result;
    }

    public async Task DeleteOwnedActivityAsync(int workspaceId, int taskId, int activityId,
        CancellationToken cancellationToken, ClientBillingAccountContext account)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        await apiClient.DeleteActivityAsync(workspaceId, taskId, activityId, cancellationToken, token);
        VerifyPageOwner(workspaceId, account, cancellationToken);
    }

    public async Task<PageDto<TaskNoteVersionDto>> ReadNoteHistoryPageAsync(int workspaceId, int taskId, PageRequest page,
        CancellationToken cancellationToken, ClientBillingAccountContext account, int? anchorNoteVersionId = null,
        int? beforeNoteVersionId = null)
    {
        var token = await GetPageTokenAsync(workspaceId, account, cancellationToken);
        var capability = await ReadPageCapabilitiesAsync(workspaceId, account, token, cancellationToken);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        if (anchorNoteVersionId is not null) RequireChildAnchorCapability(capability, "task-note-anchors");
        if (beforeNoteVersionId is not null) RequireChildAnchorCapability(capability, "task-note-before-anchors");
        if (capability is not { Version: 1 } || !capability.Collections.Contains("task-notes"))
        {
            throw new InvalidOperationException("This backend does not support task note-history paging.");
        }

        var result = await apiClient.GetTaskNotesPageAsync(workspaceId, taskId, page, cancellationToken, token,
            anchorNoteVersionId, beforeNoteVersionId);
        VerifyPageOwner(workspaceId, account, cancellationToken);
        RequireChildAnchorWindow(result, anchorNoteVersionId ?? beforeNoteVersionId);
        if (result.Items.Any(note => note.TaskId != taskId))
        {
            throw new InvalidOperationException("The note history does not match this task.");
        }

        return result;
    }
}
