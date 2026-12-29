using System.Globalization;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.DataAccess.Mcp;

namespace KanbanTasker.Api.Mcp.Authorization;

public sealed class McpTaskQueriesAdapter(McpTaskReader reader) : IDelegatedTaskReader
{
    public async Task<IReadOnlyList<DelegatedTask>> ReadAsync(int profileId, int workspaceId, int? taskId,
        string query, int afterId, int limit, CancellationToken cancellationToken)
    {
        var rows = await reader.ReadAsync(profileId, workspaceId, taskId, query, afterId, limit, cancellationToken);

        return rows.Select(row => new DelegatedTask(row.Id, row.BoardId, row.Title, row.Description, row.Column,
            row.StartAt, row.DueAt, row.EndAt, row.FinishedAt, row.ReminderOffsetMinutes, row.IsRecurring,
            row.Version.ToString(CultureInfo.InvariantCulture))).ToArray();
    }
}
