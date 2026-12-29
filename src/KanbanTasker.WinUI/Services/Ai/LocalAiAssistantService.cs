using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.AI.Abstractions;

namespace KanbanTasker.WinUI.Services.Ai;

/// <summary>Retains the initiating local persistence scope across provider callbacks.</summary>
public sealed class LocalAiAssistantService(
    IAiProvider provider,
    IAiToolCatalog catalog,
    LocalKanbanAiToolExecutor executor) : IAiAssistantService
{
    public Task<AiChatResponse> ChatAsync(AiChatRequest request, CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(request.WorkspaceId, NumberStyles.None, CultureInfo.InvariantCulture, out var workspaceId) || workspaceId <= 0)
            throw new InvalidOperationException("Select a local workspace before starting Kora.");

        var captured = executor.CaptureWorkspace(workspaceId);
        return provider.CompleteAsync(request, catalog.GetTools(), captured.ExecuteAsync, cancellationToken);
    }
}
