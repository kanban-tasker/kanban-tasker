using System;
using System.Collections.Generic;
using System.Linq;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Services;

public interface ITaskActivityRefreshNotifier
{
    event EventHandler<TaskActivityChangedEventArgs>? TaskActivityChanged;

    void NotifyTaskActivityChanged(int taskId);
}

public interface IRecentTaskActivityContextStore
{
    IReadOnlyList<TaskActivityEntryDto> GetRecentEntries();

    void ReplaceTaskEntries(int taskId, IReadOnlyList<TaskActivityEntryDto> entries);
}

public sealed class TaskActivityRefreshNotifier : ITaskActivityRefreshNotifier, IRecentTaskActivityContextStore
{
    private const int MaxTrackedTasks = 24;
    private const int MaxEntriesPerTask = 5;
    private readonly object _gate = new();
    private readonly Dictionary<int, List<TaskActivityEntryDto>> _entriesByTaskId = [];

    public event EventHandler<TaskActivityChangedEventArgs>? TaskActivityChanged;

    public void NotifyTaskActivityChanged(int taskId)
    {
        if (taskId <= 0)
        {
            return;
        }

        TaskActivityChanged?.Invoke(this, new TaskActivityChangedEventArgs(taskId));
    }

    public IReadOnlyList<TaskActivityEntryDto> GetRecentEntries()
    {
        lock (_gate)
        {
            return _entriesByTaskId.Values
                .SelectMany(entries => entries)
                .OrderByDescending(entry => entry.CreatedAt)
                .ThenByDescending(entry => entry.Id)
                .Select(Clone)
                .ToList();
        }
    }

    public void ReplaceTaskEntries(int taskId, IReadOnlyList<TaskActivityEntryDto> entries)
    {
        if (taskId <= 0)
        {
            return;
        }

        lock (_gate)
        {
            var normalized = entries
                .Where(entry => entry.TaskId == taskId && entry.DeletedAt is null)
                .OrderByDescending(entry => entry.CreatedAt)
                .ThenByDescending(entry => entry.Id)
                .Take(MaxEntriesPerTask)
                .Select(Clone)
                .ToList();

            if (normalized.Count == 0)
            {
                _entriesByTaskId.Remove(taskId);
            }
            else
            {
                _entriesByTaskId[taskId] = normalized;
            }

            if (_entriesByTaskId.Count <= MaxTrackedTasks)
            {
                return;
            }

            var staleTaskIds = _entriesByTaskId
                .OrderByDescending(pair => pair.Value.Max(entry => entry.CreatedAt))
                .Skip(MaxTrackedTasks)
                .Select(pair => pair.Key)
                .ToList();

            foreach (var staleTaskId in staleTaskIds)
            {
                _entriesByTaskId.Remove(staleTaskId);
            }
        }
    }

    private static TaskActivityEntryDto Clone(TaskActivityEntryDto entry) => new()
    {
        Id = entry.Id,
        TaskId = entry.TaskId,
        AuthorUserProfileId = entry.AuthorUserProfileId,
        AuthorDisplayName = entry.AuthorDisplayName,
        Body = entry.Body,
        CreatedAt = entry.CreatedAt,
        UpdatedAt = entry.UpdatedAt,
        DeletedAt = entry.DeletedAt
    };
}

public sealed class TaskActivityChangedEventArgs(int taskId) : EventArgs
{
    public int TaskId { get; } = taskId;
}
