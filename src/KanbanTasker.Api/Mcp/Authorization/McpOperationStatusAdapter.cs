using System.Globalization;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.DataAccess.Mcp;

namespace KanbanTasker.Api.Mcp.Authorization;

public sealed class McpOperationStatusAdapter(McpOperationStatusReader reader, TimeProvider timeProvider)
    : IDelegatedOperationStatusReader
{
    public async Task<DelegatedOperationStatus> ReadAsync(int profileId, string grantId, int workspaceId,
        string operation, string operationKey, CancellationToken cancellationToken)
    {
        var row = await reader.ReadAsync(profileId, grantId, workspaceId, operation, operationKey, cancellationToken);
        if (row is null)
        {
            return new("unknown", null, null);
        }

        if (row.ResultExpiresAt <= timeProvider.GetUtcNow() || row.Version is null)
        {
            return new("expired", null, null);
        }

        return new("completed", row.TaskId, row.Version.Value.ToString(CultureInfo.InvariantCulture));
    }
}
