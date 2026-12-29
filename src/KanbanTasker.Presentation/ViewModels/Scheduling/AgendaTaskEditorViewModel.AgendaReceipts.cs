using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class AgendaTaskEditorViewModel
{
    private readonly AgendaChecklistCoordinator? _agendaChecklists;
    private EventHandler<AgendaStepReceipt>? _agendaReceiptHandler;
    private readonly Dictionary<int, TaskStepDto> _agendaReceipts = [];

    private void ObserveAgendaReceipts(TaskCalendarItem item, int version)
    {
        if (_agendaChecklists is null) return;
        var owner = _editorOwner!;
        _agendaReceiptHandler = (_, receipt) =>
        {
            if (!IsOpen || version != _loadVersion || receipt.WorkspaceId != item.WorkspaceId
                || receipt.TaskId != item.Task.Id) return;
            VerifyEditorOwner(owner, version);
            _agendaReceipts[receipt.Step.Id] = receipt.Step;
            ApplyAgendaReceipts(CurrentTask);
        };
        _agendaChecklists.StepSaved += _agendaReceiptHandler;
    }

    private void ApplyAgendaReceipts(TaskDto task)
    {
        // Merge only loaded steps. Never replace the task or its unsent editor fields.
        foreach (var step in task.Steps)
            if (_agendaReceipts.TryGetValue(step.Id, out var saved))
            {
                step.IsComplete = saved.IsComplete;
                step.CompletedAt = saved.CompletedAt;
            }
    }

    private void ReleaseAgendaReceipts()
    {
        if (_agendaChecklists is not null && _agendaReceiptHandler is not null)
            _agendaChecklists.StepSaved -= _agendaReceiptHandler;
        _agendaReceiptHandler = null;
        _agendaReceipts.Clear();
    }
}
