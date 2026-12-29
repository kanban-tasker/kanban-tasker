using System.Globalization;
using KanbanTasker.Mcp.Contracts;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Mcp.Hosting;

public sealed class McpAppLinks(IOptionsMonitor<McpOptions> options) : IMcpAppLinks
{
    public string Task(int workspaceId, int taskId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workspaceId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(taskId);
        var origin = new Uri(options.CurrentValue.ReactContinuation, UriKind.Absolute)
            .GetLeftPart(UriPartial.Authority);

        // React's existing task deep-link contract rechecks workspace/task access.
        // No request Host, callback URI or model-provided URL participates.
        return origin + "/boards?workspaceId=" + workspaceId.ToString(CultureInfo.InvariantCulture) +
            "&taskId=" + taskId.ToString(CultureInfo.InvariantCulture);
    }
}
