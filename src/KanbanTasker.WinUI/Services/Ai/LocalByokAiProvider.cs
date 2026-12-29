using KanbanTasker.Shared.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.AI.OpenAI;
using KanbanTasker.Presentation.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.Ai;

public sealed class LocalByokAiProvider(
    ILocalOpenAiCredentialService credentialService,
    ISettingsService settingsService,
    IConfiguration configuration,
    KanbanTasker.Api.Client.KanbanApiClient apiClient) : IAiProvider
{
    public async Task<AiChatResponse> CompleteAsync(
        AiChatRequest request,
        IReadOnlyList<AiToolDefinition> tools,
        Func<AiToolCall, CancellationToken, Task<AiToolResult>> executeToolAsync,
        CancellationToken cancellationToken = default)
    {
        var apiKey = await credentialService.GetApiKeyAsync();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new AiChatResponse("Local AI needs your OpenAI API key. Add it in Settings > AI Assistant.", [], []);
        }

        await apiClient.EnsureAiRegionAvailableAsync(cancellationToken);

        var model = GetNormalizedModel();

        var provider = new OpenAiResponsesProvider(Options.Create(new OpenAiOptions
        {
            ApiKey = apiKey,
            Model = model
        }));

        return await provider.CompleteAsync(request, tools, executeToolAsync, cancellationToken);
    }

    private string GetNormalizedModel()
    {
        var fallback = configuration["OpenAI:LocalModel"] ?? configuration["OpenAI:Model"] ?? LocalAiModelCatalog.DefaultModelId;
        var raw = settingsService.Get("LocalOpenAiModel", fallback);
        var normalized = LocalAiModelCatalog.NormalizeModelId(raw);
        if (!string.Equals(raw, normalized, StringComparison.Ordinal))
        {
            settingsService.Set("LocalOpenAiModel", normalized);
        }

        return normalized;
    }
}

public sealed class LocalKanbanAiToolCatalog : IAiToolCatalog
{
    public IReadOnlyList<AiToolDefinition> GetTools()
    {
        return
        [
            new AiToolDefinition("list_boards", "List local boards.", AiToolParameterSchemas.EmptyObject()),
            new AiToolDefinition("search_tasks", "Search local tasks by text.", AiToolParameterSchemas.SearchTasks()),
            new AiToolDefinition("create_task", "Create a local Kanban task.", AiToolParameterSchemas.CreateTask()),
            new AiToolDefinition("move_task", "Move a local Kanban task.", AiToolParameterSchemas.MoveTask()),
            new AiToolDefinition("archive_task", "Archive a local Kanban task.", AiToolParameterSchemas.TaskIdOnly("The local task id to archive.")),
            new AiToolDefinition("add_step", "Add a checklist step to a local task.", AiToolParameterSchemas.AddStep()),
            new AiToolDefinition("complete_step", "Mark a local task step complete or incomplete.", AiToolParameterSchemas.CompleteStep()),
            new AiToolDefinition("post_task_activity_update", "Post a local task activity update as Kora (AI) when the user explicitly asks Kora to post an activity update. Requires taskId and body.", AiToolParameterSchemas.PostTaskActivityUpdate()),
            new AiToolDefinition("delete_task_activity_update", "Delete a local task activity update when the user explicitly asks Kora to remove that activity update. Requires taskId and activityId.", AiToolParameterSchemas.DeleteTaskActivityUpdate())
        ];
    }
}
