using System.Text;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Ai;

/// <summary>Bounded, portable Markdown for the existing durable action-result text contract.</summary>
public static class AiReadResultFormatter
{
    private const int TaskLimit = 5;
    private const int BoardLimit = 10;

    public static string Tasks(IReadOnlyList<TaskDto> tasks, IReadOnlyList<BoardDto> boards, int? workspaceId,
        long? totalCount = null)
    {
        if (tasks.Count == 0) return "No matching tasks found. Try a different search.";

        var count = totalCount ?? tasks.Count;
        var heading = $"Found {count} {(count == 1 ? "task" : "tasks")}.";
        var lines = new List<string> { heading, "" };
        foreach (var task in tasks.Take(TaskLimit))
        {
            var board = boards.FirstOrDefault(item => item.Id == task.BoardId);
            var title = Text(task.Title, 100, "Untitled task");
            var label = workspaceId is > 0 && task.Id > 0 && board is { Id: > 0 } && board.WorkspaceId == workspaceId
                ? $"[{title}](/boards?workspaceId={workspaceId}&taskId={task.Id}&boardId={board.Id})"
                : title;
            lines.Add($"- {label} — {Text(board?.Name, 60, "Board unavailable")} · {Text(task.Category, 40, "No column")}");
        }

        AddLimitNotice(lines, count, TaskLimit);
        return string.Join("\n", lines);
    }

    public static string Boards(IReadOnlyList<BoardDto> boards, long? totalCount = null)
    {
        if (boards.Count == 0) return "No boards found in this workspace.";
        var count = totalCount ?? boards.Count;
        var heading = $"Found {count} {(count == 1 ? "board" : "boards")}.";
        var lines = new List<string> { heading, "" };
        lines.AddRange(boards.Take(BoardLimit).Select(board => $"- {Text(board.Name, 100, "Untitled board")}"));
        AddLimitNotice(lines, count, BoardLimit);
        return string.Join("\n", lines);
    }

    private static void AddLimitNotice(List<string> lines, long count, int limit)
    {
        if (count <= limit) return;
        lines.Add("");
        lines.Add($"Showing the first {limit} of {count}. Narrow your search to see other results.");
    }

    private static string Text(string? value, int limit, string fallback)
    {
        var singleLine = string.Join(" ", (value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (singleLine.Length == 0) singleLine = fallback;
        if (singleLine.Length > limit)
        {
            var end = char.IsHighSurrogate(singleLine[limit - 1]) ? limit - 1 : limit;
            singleLine = singleLine[..end] + "…";
        }
        var escaped = new StringBuilder();
        foreach (var character in singleLine)
        {
            // Escape CommonMark punctuation, including HTML/entity and link delimiters.
            if (char.IsAscii(character) && !char.IsLetterOrDigit(character) && !char.IsWhiteSpace(character)) escaped.Append('\\');
            if (!char.IsControl(character)) escaped.Append(character);
        }
        return escaped.ToString();
    }
}
