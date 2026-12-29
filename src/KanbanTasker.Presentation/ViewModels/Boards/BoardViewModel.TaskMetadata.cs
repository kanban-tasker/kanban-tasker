using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private Task<PresentationTask>? _taskMetadataRead;
    private int? _taskMetadataId;
    private long _taskEditGeneration;
    private bool _serverTaskPagingAvailable;

    private async Task DetectTaskPagingAsync(CancellationToken cancellationToken)
    {
        if (!UsesActivityPaging || _cloudPageReader is not IClientTaskPageReader reader || _pageAccount is null) return;
        var owner = CaptureInitialBoardReadOwner();
        var supported = reader is IClientBoardTaskSession session
            ? await session.SupportsBoardTaskPagesAsync(_pageWorkspaceId, cancellationToken, _pageAccount)
            : await reader.SupportsTaskPagesAsync(_pageWorkspaceId, cancellationToken, _pageAccount);
        owner.Verify();
        _serverTaskPagingAvailable = supported;
        _usesTaskPages = supported && reader is IClientBoardTaskSession;
        NotifyTaskPageCommands();
    }

    public async Task<PresentationTask> EnsureCompleteTaskAsync(int taskId, CancellationToken cancellationToken = default)
    {
        var task = Board.Tasks.FirstOrDefault(item => item.ID == taskId);
        if (task?.HasCompleteDetails == true) return task;
        if (_cloudPageReader is not IClientTaskPageReader reader || !UsesActivityPaging || _pageAccount is null)
            throw new InvalidOperationException("The complete task reader is unavailable.");

        if (_taskMetadataId != taskId || _taskMetadataRead is null)
        {
            _taskMetadataId = taskId;
            _taskMetadataRead = ReadTaskMetadataAsync(reader, task, taskId, cancellationToken);
        }
        var pending = _taskMetadataRead;
        try { return await pending; }
        finally
        {
            if (ReferenceEquals(_taskMetadataRead, pending))
            {
                _taskMetadataRead = null;
                _taskMetadataId = null;
            }
        }
    }

    private async Task<PresentationTask> ReadTaskMetadataAsync(IClientTaskPageReader reader, PresentationTask? summary,
        int taskId, CancellationToken cancellationToken)
    {
        var owner = CaptureInitialBoardReadOwner();
        var metadata = await reader.ReadTaskMetadataAsync(owner.WorkspaceId, taskId, cancellationToken, owner.Account!);
        cancellationToken.ThrowIfCancellationRequested();
        owner.Verify();
        if (metadata.Id != taskId || metadata.BoardId != Board.ID)
            throw new InvalidOperationException("The task is not in this board.");

        var task = summary ?? new PresentationTask(new KanbanTasker.Shared.Dto.TaskDto { Id = taskId, BoardId = Board.ID }) { Board = Board };
        owner.Commit(() =>
        {
            task.ApplyMetadata(metadata);
        });
        return task;
    }
}
