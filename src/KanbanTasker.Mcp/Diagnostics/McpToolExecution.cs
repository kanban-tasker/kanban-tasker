using System.Diagnostics;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Mcp.Mapping;
using ModelContextProtocol.Protocol;

namespace KanbanTasker.Mcp.Diagnostics;

internal static class McpToolExecution
{
    public static async ValueTask<CallToolResult> ExecuteAsync(Func<ValueTask<CallToolResult>> execute,
        bool mutation, Func<DelegatedExecutionContext?> context, IMcpToolDiagnostics? diagnostics,
        string? tool, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var outcome = "operation_unavailable";
        try
        {
            var result = await McpToolResults.ExecuteAsync(execute, mutation, cancellationToken);
            outcome = Outcome(result);

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = "cancelled";
            throw;
        }
        finally
        {
            try
            {
                diagnostics?.Record(context(), tool, outcome, Stopwatch.GetElapsedTime(started));
            }
            catch (Exception)
            {
                // A telemetry exporter failure cannot change an already committed
                // mutation's result. Durable receipts remain the recovery authority.
            }
        }
    }

    private static string Outcome(CallToolResult result)
    {
        if (result.IsError != true)
        {
            return "success";
        }

        if (result.StructuredContent is { } content && content.TryGetProperty("code", out var code) &&
            code.ValueKind == System.Text.Json.JsonValueKind.String)
        {
            return code.GetString() ?? "operation_unavailable";
        }

        return "operation_unavailable";
    }
}
