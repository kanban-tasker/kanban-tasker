using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services.Ai;

public sealed partial class AiWorkspaceContextProvider
{
    private async Task<AiWorkspaceContextDto?> ReadRemoteSnapshotAsync(ClientAiWorkspaceContextOption context, CancellationToken cancellationToken)
    {
        if (dataMode?.IsCloudMode != true) return null;
        if (apiClient is null || workspace?.CurrentWorkspaceId is not int workspaceId || session is null || tokens is null
            || session.GetRememberedUser()?.Id is not int accountId)
            throw new InvalidOperationException("Sign in and select a cloud workspace before using Kora context.");

        var account = new ClientBillingAccountContext(accountId, session.AuthenticationGeneration);
        var token = await tokens.GetAccessTokenAsync(cancellationToken);
        VerifyRemoteContextOwner(workspaceId, account, cancellationToken);
        if (string.IsNullOrWhiteSpace(token)) throw new UnauthorizedAccessException("Sign in to load Kora context.");
        var capability = await apiClient.GetPagingCapabilitiesAsync(cancellationToken, token);
        VerifyRemoteContextOwner(workspaceId, account, cancellationToken);
        if (capability is not { Version: 1 } || !capability.Collections.Contains("ai-workspace-context"))
            throw new InvalidOperationException("The backend does not support this app's bounded Kora context.");

        AiWorkspaceContextDto snapshot;
        try
        {
            snapshot = await apiClient.GetAiWorkspaceContextAsync(workspaceId,
                new() { Profile = "winui-v1", BoardId = context.BoardId }, cancellationToken, token);
        }
        catch (KanbanApiException exception) when (exception.Code == "ai_context_scope_too_large")
        {
            throw new AiWorkspaceContextScopeException(!context.IsAllBoards);
        }
        VerifyRemoteContextOwner(workspaceId, account, cancellationToken);
        if (snapshot.WorkspaceId != workspaceId || snapshot.Profile != "winui-v1")
            throw new InvalidOperationException("The Kora context response did not match this workspace.");
        return snapshot;
    }

    private void VerifyRemoteContextOwner(int workspaceId, ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (dataMode?.IsCloudMode != true || workspace?.CurrentWorkspaceId != workspaceId || account.AccountId is not int accountId)
            throw new OperationCanceledException("The Kora workspace changed.");
        session!.CommitAccountState(accountId, account.AuthenticationGeneration, () => { });
    }

    private static ClientAiChatMessage FormatRemoteSnapshot(AiWorkspaceContextDto snapshot,
        ClientAiWorkspaceContextOption context, CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        builder.AppendLine("Current Kanban Tasker workspace snapshot for answering the user.");
        builder.AppendLine($"Today is {DateTimeOffset.Now:yyyy-MM-dd}. Use this snapshot when reasoning about due dates, priority, columns, and board summaries.");
        builder.AppendLine(context.IsAllBoards ? "Context includes all loaded boards."
            : $"Context is limited to board id {context.BoardId}: {snapshot.Boards.FirstOrDefault()?.Name}.");
        builder.AppendLine("Boards:");
        if (snapshot.Boards.Count == 0) builder.AppendLine("- No boards loaded.");
        foreach (var board in snapshot.Boards)
        {
            var columns = board.Columns.Count == 0 ? "No columns loaded" : string.Join(", ", board.Columns.Select(column => column.ColumnName));
            builder.AppendLine($"- Board {board.Id}: {Normalize(board.Name, "Untitled board")}; columns: {columns}");
        }
        builder.AppendLine("Active tasks:");
        if (snapshot.Tasks.Count == 0) builder.AppendLine("- No active tasks loaded.");
        foreach (var task in snapshot.Tasks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AppendRemoteTask(builder, task, snapshot);
        }
        var omitted = Math.Max(0, snapshot.ActiveTaskCount - snapshot.Tasks.Count);
        if (omitted > 0) builder.AppendLine($"{omitted} additional active tasks were omitted from this snapshot.");
        AppendRemoteActivity(builder, snapshot);
        builder.AppendLine("Only use listed activity IDs for activity deletion. If the intended activity entry is not listed, ask the user which update to delete.");
        builder.AppendLine("If the user requests a change, propose the change clearly; do not claim a board mutation succeeded unless the app confirms it.");
        return new("system", builder.ToString().Trim());
    }

    private static void AppendRemoteTask(StringBuilder builder, AiContextTaskDto task, AiWorkspaceContextDto snapshot)
    {
        builder.Append($"- Task {task.Id}: {Normalize(task.Title, "Untitled task")}");
        builder.Append($"; board={snapshot.Boards.FirstOrDefault(board => board.Id == task.BoardId)?.Name ?? task.BoardId.ToString()}");
        builder.Append($"; column={Normalize(task.Category, "Unknown")}; priority={Normalize(task.ColorKey, "None")}");
        builder.Append($"; due={task.DueAt?.ToString("yyyy-MM-dd HH:mm") ?? "none"}");
        if (task.StartAt is not null) builder.Append($"; start={task.StartAt.Value:yyyy-MM-dd HH:mm}");
        if (task.EndAt is not null) builder.Append($"; end={task.EndAt.Value:yyyy-MM-dd HH:mm}");
        if (!string.IsNullOrWhiteSpace(task.Tags)) builder.Append($"; tags={task.Tags.Trim()}");
        if (task.Steps.Count > 0)
            builder.Append("; checklist=" + string.Join(" | ", task.Steps.OrderBy(step => step.Position).Take(MaxStepsPerTask)
                .Select(step => $"{(step.IsComplete ? "done" : "open")}:{Normalize(step.Title, "Untitled step")}")));
        builder.AppendLine();
    }

    private static void AppendRemoteActivity(StringBuilder builder, AiWorkspaceContextDto snapshot)
    {
        var activity = snapshot.ActivityEntries
            .OrderByDescending(entry => entry.CreatedAt).ThenByDescending(entry => entry.Id).Take(MaxActivityEntries).ToArray();
        builder.AppendLine("Recent task activity entries:");
        if (activity.Length == 0) builder.AppendLine("- No recent activity entries loaded.");
        foreach (var entry in activity)
        {
            builder.Append($"- Activity {entry.Id}: task={entry.TaskId}; author={Normalize(entry.AuthorDisplayName, "Unknown")}");
            builder.Append($"; created={entry.CreatedAt:yyyy-MM-dd HH:mm}; body=");
            builder.AppendLine(Truncate(Normalize(entry.Body, string.Empty), MaxActivityBodyLength));
        }
    }
}
