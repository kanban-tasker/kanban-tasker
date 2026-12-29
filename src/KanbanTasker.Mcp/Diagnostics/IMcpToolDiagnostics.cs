using KanbanTasker.Application.DelegatedAccess;

namespace KanbanTasker.Mcp.Diagnostics;

/// <summary>Host diagnostics receive verified authority and safe outcomes, never tool arguments or credentials.</summary>
public interface IMcpToolDiagnostics
{
    void Record(DelegatedExecutionContext? context, string? tool, string outcome, TimeSpan elapsed);
}
