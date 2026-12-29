using KanbanTasker.Shared.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Api.Client;

namespace KanbanTasker.WinUI.Services.Ai;

public sealed partial class AiWorkspaceContextProvider(
    IBoardServices boardServices,
    ITaskServices taskServices,
    IRecentTaskActivityContextStore recentTaskActivityContextStore,
    KanbanApiClient? apiClient = null,
    IWorkspaceContext? workspace = null,
    IBackendSessionService? session = null,
    IApiAccessTokenProvider? tokens = null,
    IWorkspaceDataModeService? dataMode = null) : IAiWorkspaceContextProvider, IClientAiContextPageReader
{
    private const int MaxTasks = 200;
    private const int MaxStepsPerTask = 5;
    private const int MaxActivityEntries = 30;
    private const int MaxActivityEntriesPerTask = 3;
    private const int MaxActivityBodyLength = 200;

    public async Task<IReadOnlyList<ClientAiWorkspaceContextOption>> GetAvailableContextsAsync(CancellationToken cancellationToken = default)
    {
        var localOwner = CaptureLocalContextOwner(cancellationToken);
        var localBoards = LocalTaskScope.CaptureBoards(boardServices, workspace?.CurrentWorkspaceId);
        return await Task.Run<IReadOnlyList<ClientAiWorkspaceContextOption>>(() =>
        {
            localOwner();
            var choices = new List<ClientAiWorkspaceContextOption> { ClientAiWorkspaceContextOption.AllBoards };
            choices.AddRange(ReadBoards(localBoards)
                .Select(board => new ClientAiWorkspaceContextOption(board.Id, Normalize(board.Name, "Untitled board"))));
            localOwner();
            return choices;
        }, cancellationToken);
    }

    public async Task<ClientAiChatMessage> BuildContextMessageAsync(CancellationToken cancellationToken = default)
        => await BuildContextMessageAsync(ClientAiWorkspaceContextOption.AllBoards, cancellationToken);

    public async Task<ClientAiChatMessage> BuildContextMessageAsync(ClientAiWorkspaceContextOption context, CancellationToken cancellationToken = default)
    {
        if (dataMode?.IsCloudMode == true)
        {
            var remote = await ReadRemoteSnapshotAsync(context, cancellationToken);
            return FormatRemoteSnapshot(remote ?? throw new OperationCanceledException("The Kora mode changed."), context, cancellationToken);
        }
        var verifyOwner = CaptureLocalContextOwner(cancellationToken);
        var localBoards = LocalTaskScope.CaptureBoards(boardServices, workspace?.CurrentWorkspaceId);
        var localTasks = LocalTaskScope.Capture(taskServices, workspace?.CurrentWorkspaceId);
        return await Task.Run(() =>
        {
            verifyOwner();

            var allBoards = ReadBoards(localBoards);
            var boards = context.IsAllBoards
                ? allBoards
                : allBoards.Where(board => board.Id == context.BoardId).ToList();
            var boardIds = boards.Select(board => board.Id).ToHashSet();
            var allActiveTasks = localTasks.GetTasks()
                .Where(task => !task.IsArchived && boardIds.Contains(task.BoardId))
                .OrderBy(task => task.DueAt ?? DateTimeOffset.MaxValue)
                .ThenBy(task => task.BoardId)
                .ThenBy(task => task.Category)
                .ThenBy(task => task.PositionKey)
                .ThenBy(task => task.Id)
                .ToList();
            var activeTasks = allActiveTasks.Take(MaxTasks).ToList();
            var omittedTaskCount = Math.Max(0, allActiveTasks.Count - activeTasks.Count);
            var columnsByBoard = boards.ToDictionary(board => board.Id,
                board => localBoards.GetColumns(board.Id).OrderBy(column => column.Position).ToList());
            verifyOwner();

            var builder = new StringBuilder();
            builder.AppendLine("Current Kanban Tasker workspace snapshot for answering the user.");
            builder.AppendLine($"Today is {DateTimeOffset.Now:yyyy-MM-dd}. Use this snapshot when reasoning about due dates, priority, columns, and board summaries.");
            builder.AppendLine(context.IsAllBoards
                ? "Context includes all loaded boards."
                : boards.Count > 0
                    ? $"Context is limited to board id {context.BoardId}: {boards[0].Name}."
                    : $"Selected board id {context.BoardId} is unavailable. Tell the user this board could not be loaded.");
            builder.AppendLine("Boards:");

            if (boards.Count == 0)
            {
                builder.AppendLine("- No boards loaded.");
            }
            else
            {
                foreach (var board in boards)
                {
                    var columns = columnsByBoard.TryGetValue(board.Id, out var boardColumns) && boardColumns.Count > 0
                        ? string.Join(", ", boardColumns.Select(column => column.ColumnName))
                        : "No columns loaded";
                    builder.AppendLine($"- Board {board.Id}: {Normalize(board.Name, "Untitled board")}; columns: {columns}");
                }
            }

            builder.AppendLine("Active tasks:");
            if (activeTasks.Count == 0)
            {
                builder.AppendLine("- No active tasks loaded.");
            }
            else
            {
                foreach (var task in activeTasks)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    builder.Append("- Task ");
                    builder.Append(task.Id);
                    builder.Append(": ");
                    builder.Append(Normalize(task.Title, "Untitled task"));
                    builder.Append("; board=");
                    builder.Append(boards.FirstOrDefault(board => board.Id == task.BoardId)?.Name ?? task.BoardId.ToString());
                    builder.Append("; column=");
                    builder.Append(Normalize(task.Category, "Unknown"));
                    builder.Append("; priority=");
                    builder.Append(Normalize(task.ColorKey, "None"));
                    builder.Append("; due=");
                    builder.Append(task.DueAt?.ToString("yyyy-MM-dd HH:mm") ?? "none");
                    if (task.StartAt is not null)
                    {
                        builder.Append("; start=");
                        builder.Append(task.StartAt.Value.ToString("yyyy-MM-dd HH:mm"));
                    }

                    if (task.EndAt is not null)
                    {
                        builder.Append("; end=");
                        builder.Append(task.EndAt.Value.ToString("yyyy-MM-dd HH:mm"));
                    }

                    if (!string.IsNullOrWhiteSpace(task.Tags))
                    {
                        builder.Append("; tags=");
                        builder.Append(task.Tags.Trim());
                    }

                    var steps = GetLoadedStepSummary(task);
                    if (!string.IsNullOrWhiteSpace(steps))
                    {
                        builder.Append("; checklist=");
                        builder.Append(steps);
                    }

                    builder.AppendLine();
                }
            }

            if (omittedTaskCount > 0)
            {
                builder.AppendLine($"{omittedTaskCount} additional active tasks were omitted from this snapshot.");
            }

            AppendActivitySummary(builder, activeTasks);
            verifyOwner();
            builder.AppendLine("Only use listed activity IDs for activity deletion. If the intended activity entry is not listed, ask the user which update to delete.");
            builder.AppendLine("If the user requests a change, propose the change clearly; do not claim a board mutation succeeded unless the app confirms it.");
            return new ClientAiChatMessage("system", builder.ToString().Trim());
        }, cancellationToken);
    }

    private Action CaptureLocalContextOwner(CancellationToken cancellationToken)
    {
        var workspaceId = workspace?.CurrentWorkspaceId;
        var accountId = session?.GetRememberedUser()?.Id;
        var generation = session?.AuthenticationGeneration;
        void Verify()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (dataMode?.IsCloudMode == true || workspace?.CurrentWorkspaceId != workspaceId ||
                session?.GetRememberedUser()?.Id != accountId || session?.AuthenticationGeneration != generation)
                throw new OperationCanceledException("The local Kora workspace changed.");
        }
        Verify();
        return Verify;
    }

    private static List<BoardDto> ReadBoards(IBoardServices boards) => boards.GetBoards()
        .Where(board => board.ArchivedAt is null).OrderBy(board => board.Name).ToList();

    private static string GetLoadedStepSummary(TaskDto task)
    {
        if (task.Steps.Count == 0)
        {
            return string.Empty;
        }

        return string.Join(" | ", task.Steps
            .OrderBy(step => step.Position)
            .Take(MaxStepsPerTask)
            .Select(step => $"{(step.IsComplete ? "done" : "open")}:{Normalize(step.Title, "Untitled step")}"));
    }

    private void AppendActivitySummary(StringBuilder builder, IReadOnlyList<TaskDto> tasks)
    {
        var taskIds = tasks.Select(task => task.Id).ToHashSet();
        var activity = recentTaskActivityContextStore.GetRecentEntries()
            .Where(entry => taskIds.Contains(entry.TaskId))
            .GroupBy(entry => entry.TaskId)
            .SelectMany(group => group
                .OrderByDescending(entry => entry.CreatedAt)
                .ThenByDescending(entry => entry.Id)
                .Take(MaxActivityEntriesPerTask))
            .OrderByDescending(entry => entry.CreatedAt)
            .ThenByDescending(entry => entry.Id)
            .Take(MaxActivityEntries)
            .ToList();

        builder.AppendLine("Recent task activity entries:");
        Debug.WriteLine($"[KoraContext] Recent cached activity entries included: {activity.Count}; candidate tasks: {tasks.Count}.");
        if (activity.Count == 0)
        {
            builder.AppendLine("- No recent activity entries loaded.");
            return;
        }

        foreach (var entry in activity
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.Id)
            .Take(MaxActivityEntries))
        {
            builder.Append("- Activity ");
            builder.Append(entry.Id);
            builder.Append(": task=");
            builder.Append(entry.TaskId);
            builder.Append("; author=");
            builder.Append(Normalize(entry.AuthorDisplayName, "Unknown"));
            builder.Append("; created=");
            builder.Append(entry.CreatedAt.ToString("yyyy-MM-dd HH:mm"));
            builder.Append("; body=");
            builder.Append(Truncate(Normalize(entry.Body, string.Empty), MaxActivityBodyLength));
            builder.AppendLine();
        }
    }

    private static string Normalize(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength), "...");
}
