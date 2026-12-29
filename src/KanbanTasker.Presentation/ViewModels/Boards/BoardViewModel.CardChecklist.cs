using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private readonly IAgendaChecklistSessionFactory? _checklistSessions;

    private BoardCardChecklist CreateCardChecklist(KanbanTaskCard card, int taskId)
    {
        var board = Board;
        var cloud = _cloudPageReader is not null || _dataModeService?.IsCloudMode == true;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        var reader = _cloudPageReader as IClientTaskChildSession;
        var account = _pageAccount;
        var workspace = board.WorkspaceId ?? 0;
        IAgendaChecklistSession? local = null;
        bool Current() => ReferenceEquals(board, Board)
            && cloud == (_cloudPageReader is not null || _dataModeService?.IsCloudMode == true)
            && (!cloud || ReferenceEquals(commit, _commitPageOwner) && owner?.Invoke() == true)
            && (local?.IsCurrent != false);

        async Task<PageDto<TaskStepDto>> Read(TaskWindowRead seek, CancellationToken token)
        {
            if (!Current()) throw new OperationCanceledException();
            PageDto<TaskStepDto> page;
            if (cloud)
            {
                if (reader is null || account is null)
                    throw new InvalidOperationException("Reopen this board to load checklist pages.");
                page = await reader.ReadStepsPageAsync(workspace, taskId,
                    new PageRequest { PageSize = 50, Cursor = seek.Cursor }, token, account, seek.AnchorTaskId, seek.BeforeTaskId);
            }
            else
            {
                // Reuse the bounded local transport, never the agenda coordinator or its mutation path.
                local ??= _checklistSessions?.Capture(workspace, taskId)
                    ?? throw new InvalidOperationException("Reopen this board to load checklist pages.");
                page = await local.ReadAsync(seek, 50, token);
            }
            if (!Current()) throw new OperationCanceledException();
            if (page.Items.Any(step => step.TaskId != taskId)) throw new InvalidOperationException("The checklist owner changed.");
            return page;
        }
        return new(card, Read, Current);
    }
}
