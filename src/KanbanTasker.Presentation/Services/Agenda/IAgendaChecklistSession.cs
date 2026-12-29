using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Services;

public sealed class AgendaStepRejectedException(string message) : Exception(message);

/// <summary>Captured account, data mode and task ownership; never consults a later selected workspace for a write.</summary>
public interface IAgendaChecklistSession
{
    string Identity { get; }
    int WorkspaceId { get; }
    int TaskId { get; }
    bool IsCurrent { get; }
    Task<PageDto<TaskStepDto>> ReadAsync(TaskWindowRead seek, int pageSize, CancellationToken cancellationToken);
    Task<TaskStepDto> ReadOwnedStepAsync(int stepId);
    Task<TaskStepDto> SaveAsync(TaskStepDto step);
}

public interface IAgendaChecklistSessionFactory
{
    IAgendaChecklistSession Capture(int workspaceId, int taskId);
}
