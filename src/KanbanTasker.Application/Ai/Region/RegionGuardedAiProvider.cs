using KanbanTasker.AI.Abstractions;

namespace KanbanTasker.Application.Ai.Region;

/// <summary>Defense at dispatch for internal callers that bypass a chat use case.</summary>
public sealed class RegionGuardedAiProvider(IAiProvider provider, IAiRegionalPolicy policy) : IAiProvider
{
    public Task<AiChatResponse> CompleteAsync(
        AiChatRequest request,
        IReadOnlyList<AiToolDefinition> tools,
        Func<AiToolCall, CancellationToken, Task<AiToolResult>> executeToolAsync,
        CancellationToken cancellationToken = default)
    {
        policy.EnsureNewWorkAllowed();
        return provider.CompleteAsync(request, tools, executeToolAsync, cancellationToken);
    }
}
