using System.Diagnostics.Metrics;

namespace KanbanTasker.Api.Mcp.Admission;

internal static class McpAdmissionMetrics
{
    internal const string Name = "KanbanTasker.Mcp.Admission";
    private static readonly Meter Meter = new(Name);
    internal static readonly UpDownCounter<int> Reads = Meter.CreateUpDownCounter<int>("mcp.reads.active");
    internal static readonly UpDownCounter<int> Writes = Meter.CreateUpDownCounter<int>("mcp.writes.active");
    internal static readonly UpDownCounter<int> Database = Meter.CreateUpDownCounter<int>("mcp.database.checkouts");
}
