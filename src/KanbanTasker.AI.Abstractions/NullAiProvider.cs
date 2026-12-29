namespace KanbanTasker.AI.Abstractions;

public sealed class NullAiProvider : IAiProvider
{
    public Task<AiChatResponse> CompleteAsync(
        AiChatRequest request,
        IReadOnlyList<AiToolDefinition> tools,
        Func<AiToolCall, CancellationToken, Task<AiToolResult>> executeToolAsync,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(new AiChatResponse(
            "AI is not configured. Add an OpenAI API key on the backend or configure local BYOK in the desktop app.",
            [],
            []));
    }
}
