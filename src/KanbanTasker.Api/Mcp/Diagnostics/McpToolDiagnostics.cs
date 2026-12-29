using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Mcp.Diagnostics;

namespace KanbanTasker.Api.Mcp.Diagnostics;

public sealed class McpToolDiagnostics(ILogger<McpToolDiagnostics> logger) : IMcpToolDiagnostics
{
    private static readonly Meter Meter = new(KanbanApiMeters.Name);
    private static readonly Counter<long> Calls = Meter.CreateCounter<long>("kanban_mcp_tool_calls_total");
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("kanban_mcp_tool_duration_ms");

    public void Record(DelegatedExecutionContext? context, string? tool, string outcome, TimeSpan elapsed)
    {
        var operation = NormalizeTool(tool);
        var result = NormalizeOutcome(outcome);
        var tags = new TagList { { "tool", operation }, { "outcome", result } };
        Calls.Add(1, tags);
        Duration.Record(Math.Max(0, elapsed.TotalMilliseconds), tags);

        // Identifiers are verified, but client/grant strings are still excluded from
        // logs. Digests correlate an event with the durable grant/receipt on review.
        logger.LogInformation(
            "MCP tool {Tool}; Outcome={Outcome}; ProfileId={ProfileId}; ClientDigest={ClientDigest}; GrantDigest={GrantDigest}; TraceId={TraceId}",
            operation, result, context?.UserProfileId, Digest(context?.ClientId), Digest(context?.GrantId),
            Activity.Current?.TraceId.ToString() ?? "-");
    }

    private static string Digest(string? value)
        => value is null ? "-" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..24];

    private static string NormalizeTool(string? tool) => tool switch
    {
        "list_workspaces" or "list_boards" or "get_board" or "search_tasks" or "get_task" or
        "create_task" or "update_task" or "complete_task" or "move_task" or "get_operation_status" => tool,
        _ => "unknown"
    };

    private static string NormalizeOutcome(string outcome) => outcome switch
    {
        "success" or "cancelled" or "access_denied" or "invalid_request" or "conflict" or "plan_limit" or
        "dependency_unavailable" or "throttled" or "admission_unavailable" or "operation_result_expired" or
        "result_too_large" or "operation_unavailable" or "operation_outcome_unknown" => outcome,
        _ => "unknown"
    };
}
