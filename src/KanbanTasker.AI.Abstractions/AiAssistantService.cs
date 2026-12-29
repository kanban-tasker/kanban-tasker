namespace KanbanTasker.AI.Abstractions;

public sealed class AiAssistantService(
    IAiProvider provider,
    IAiToolCatalog toolCatalog,
    IAiToolExecutor toolExecutor) : IAiAssistantService
{
    public Task<AiChatResponse> ChatAsync(AiChatRequest request, CancellationToken cancellationToken = default)
    {
        var tools = toolCatalog.GetTools();
        return provider.CompleteAsync(request, tools, toolExecutor.ExecuteAsync, cancellationToken);
    }
}
