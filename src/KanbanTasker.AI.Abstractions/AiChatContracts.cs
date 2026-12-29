using System.Text.Json;

namespace KanbanTasker.AI.Abstractions;

public sealed record AiChatMessage(string Role, string Content);

public sealed record AiChatRequest(
    IReadOnlyList<AiChatMessage> Messages,
    string? WorkspaceId = null,
    string? BoardId = null,
    bool AllowDestructiveActions = false);

public sealed record AiToolDefinition(
    string Name,
    string Description,
    JsonElement ParametersSchema,
    bool RequiresConfirmation = false);

public sealed record AiToolCall(string Name, JsonElement Arguments);

public sealed record AiToolResult(string Name, bool Success, string Content, object? Data = null);

public sealed record AiPendingAction(string Name, string Description, JsonElement Arguments);

public sealed record AiChatResponse(
    string AssistantMessage,
    IReadOnlyList<AiPendingAction> PendingActions,
    IReadOnlyList<AiToolResult> ToolResults,
    AiUsageMetadata? Usage = null);

public sealed record AiUsageMetadata(
    int? InputTokens = null,
    int? OutputTokens = null,
    int? TotalTokens = null,
    string? Model = null,
    int? CachedInputTokens = null,
    int? CacheWriteTokens = null);

public interface IAiProvider
{
    Task<AiChatResponse> CompleteAsync(
        AiChatRequest request,
        IReadOnlyList<AiToolDefinition> tools,
        Func<AiToolCall, CancellationToken, Task<AiToolResult>> executeToolAsync,
        CancellationToken cancellationToken = default);
}

public interface IAiToolCatalog
{
    IReadOnlyList<AiToolDefinition> GetTools();
}

public interface IAiToolExecutor
{
    Task<AiToolResult> ExecuteAsync(AiToolCall call, CancellationToken cancellationToken = default);
}

public interface IAiAssistantService
{
    Task<AiChatResponse> ChatAsync(AiChatRequest request, CancellationToken cancellationToken = default);
}
