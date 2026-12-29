using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KanbanTasker.AI.Abstractions;
using Microsoft.Extensions.Options;
using OpenAI.Responses;

namespace KanbanTasker.AI.OpenAI;

public sealed partial class OpenAiResponsesProvider(IOptions<OpenAiOptions> options) : IAiProvider
{
    private readonly OpenAiOptions _options = options.Value;

    public async Task<AiChatResponse> CompleteAsync(
        AiChatRequest request,
        IReadOnlyList<AiToolDefinition> tools,
        Func<AiToolCall, CancellationToken, Task<AiToolResult>> executeToolAsync,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            return new AiChatResponse("AI is not configured. Set OpenAI:ApiKey on the server or use local BYOK.", [], []);
        }

        var client = new ResponsesClient(_options.ApiKey);
        var options = BuildOptions(request, tools);
        var result = await client.CreateResponseAsync(options, cancellationToken: cancellationToken);
        var response = result.Value;
        var detailedUsage = ReadDetailedUsage(result.GetRawResponse().Content);

        // Keep data-changing actions in the tool path so the app can execute them through
        // Kanban's validated tool executor and record the result in conversation history.
        var text = response.GetOutputText() ?? string.Empty;
        var pending = ReadPendingActions(response, tools);
        if (pending.Count == 0)
        {
            pending = TryReadPendingActions(text);
        }

        return new AiChatResponse(
            CleanAssistantMessage(text, pending),
            pending,
            [],
            new AiUsageMetadata(
                Model: _options.Model,
                InputTokens: response.Usage?.InputTokenCount,
                OutputTokens: response.Usage?.OutputTokenCount,
                TotalTokens: response.Usage is { } usage
                    ? usage.InputTokenCount + usage.OutputTokenCount
                    : null,
                CachedInputTokens: detailedUsage.CachedInputTokens,
                CacheWriteTokens: detailedUsage.CacheWriteTokens));
    }

    private CreateResponseOptions BuildOptions(AiChatRequest request, IReadOnlyList<AiToolDefinition> tools)
    {
        var options = new CreateResponseOptions
        {
            Model = _options.Model,
            Instructions = BuildInstructions(tools),
            ParallelToolCallsEnabled = false,
            MaxToolCallCount = 1,
            // Kora's published reservation policy is based on a 2,000-token ceiling.
            // Keep the provider boundary at or below that ceiling so a deployment
            // override cannot produce more billable output than was quoted.
            MaxOutputTokenCount = Math.Clamp(_options.MaxOutputTokens, 1, 2_000)
        };

        foreach (var tool in tools)
        {
            AiToolParameterSchemas.EnsureStrictObjectSchema(tool);
            options.Tools.Add(ResponseTool.CreateFunctionTool(
                tool.Name,
                BinaryData.FromString(tool.ParametersSchema.GetRawText()),
                strictModeEnabled: true,
                tool.Description));
        }

        foreach (var message in request.Messages)
        {
            options.InputItems.Add(CreateInputItem(message));
        }

        return options;
    }

    internal static DetailedTokenUsage ReadDetailedUsage(BinaryData content)
    {
        try
        {
            using var document = JsonDocument.Parse(content.ToString());
            if (!document.RootElement.TryGetProperty("usage", out var usage) ||
                !usage.TryGetProperty("input_tokens_details", out var details))
            {
                return default;
            }

            return new DetailedTokenUsage(
                ReadNonNegativeInt(details, "cached_tokens"),
                ReadNonNegativeInt(details, "cache_write_tokens"));
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static int? ReadNonNegativeInt(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) &&
        value.TryGetInt32(out var count) &&
        count >= 0
            ? count
            : null;

    private static ResponseItem CreateInputItem(AiChatMessage message)
    {
        var content = message.Content;
        return message.Role.ToLowerInvariant() switch
        {
            "system" => ResponseItem.CreateSystemMessageItem(content),
            "developer" => ResponseItem.CreateDeveloperMessageItem(content),
            "assistant" => ResponseItem.CreateAssistantMessageItem(content),
            _ => ResponseItem.CreateUserMessageItem(content)
        };
    }

    private static string BuildInstructions(IReadOnlyList<AiToolDefinition> tools)
    {
        var builder = new StringBuilder();
        builder.AppendLine("You are Kora, an AI task assistant for Kanban Tasker. Help users plan and update their boards.");
        builder.AppendLine("When the user asks you to make a supported task change, use a native tool call. The app executes supported tool calls automatically through validated Kanban services and records the result in conversation history.");
        builder.AppendLine("If required identifiers or intent are missing or ambiguous, ask a brief clarifying question instead of guessing or calling a tool.");
        builder.AppendLine("If native tool calling is unavailable, propose exactly one fenced JSON action block in this shape: { \"actions\": [{ \"name\": \"tool_name\", \"description\": \"Action summary.\", \"arguments\": { } }] }.");
        builder.AppendLine("For task activity posts, call post_task_activity_update with taskId and body. For task activity deletion, call delete_task_activity_update with taskId and activityId only when the target activity id is clear; otherwise ask which activity update to delete.");
        builder.AppendLine("Available tools:");
        foreach (var tool in tools)
        {
            builder.AppendLine($"- {tool.Name}: {tool.Description}");
        }

        return builder.ToString();
    }

    internal static IReadOnlyList<AiPendingAction> ReadPendingActions(
        ResponseResult response,
        IReadOnlyList<AiToolDefinition> tools)
    {
        var descriptions = tools.ToDictionary(
            tool => tool.Name,
            tool => tool.Description,
            StringComparer.OrdinalIgnoreCase);

        return response.OutputItems
            .OfType<FunctionCallResponseItem>()
            .Select(call => ReadFunctionCall(call, descriptions))
            .Where(action => !string.IsNullOrWhiteSpace(action.Name))
            .ToList();
    }

    private static AiPendingAction ReadFunctionCall(
        FunctionCallResponseItem call,
        IReadOnlyDictionary<string, string> toolDescriptions)
    {
        var name = call.FunctionName;
        if (string.IsNullOrWhiteSpace(name))
        {
            return new AiPendingAction(string.Empty, string.Empty, EmptyJsonObject());
        }

        JsonElement arguments;
        try
        {
            arguments = JsonDocument.Parse(call.FunctionArguments.ToString()).RootElement.Clone();
        }
        catch
        {
            arguments = EmptyJsonObject();
        }

        return new AiPendingAction(name, DescribeAction(name, arguments, toolDescriptions), arguments);
    }

    private static string DescribeAction(
        string name,
        JsonElement arguments,
        IReadOnlyDictionary<string, string> toolDescriptions)
    {
        if (name.Equals("post_task_activity_update", StringComparison.OrdinalIgnoreCase)
            && arguments.TryGetProperty("taskId", out var taskId)
            && taskId.TryGetInt32(out var value))
        {
            return $"Post activity update to task #{value}.";
        }

        if (name.Equals("delete_task_activity_update", StringComparison.OrdinalIgnoreCase)
            && arguments.TryGetProperty("taskId", out var deleteTaskId)
            && deleteTaskId.TryGetInt32(out var deleteTaskIdValue))
        {
            return $"Delete activity update from task #{deleteTaskIdValue}.";
        }

        return toolDescriptions.TryGetValue(name, out var description)
            ? description
            : $"Run {name}.";
    }

    internal static IReadOnlyList<AiPendingAction> TryReadPendingActions(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        foreach (var json in GetCandidateJsonBlocks(text))
        {
            var actions = TryParsePendingActions(json);
            if (actions.Count > 0)
            {
                return actions;
            }
        }

        return [];
    }

    internal static string CleanAssistantMessage(string? text, IReadOnlyList<AiPendingAction> pendingActions)
    {
        text ??= string.Empty;

        if (pendingActions.Count == 0)
        {
            return text;
        }

        var cleaned = FencedJsonRegex().Replace(text, string.Empty).Trim();
        if (LooksLikeJsonObject(cleaned))
        {
            cleaned = string.Empty;
        }

        return string.IsNullOrWhiteSpace(cleaned)
            ? "Kora is updating your board..."
            : cleaned;
    }

    private static IReadOnlyList<AiPendingAction> TryParsePendingActions(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            if (doc.RootElement.TryGetProperty("actions", out var actions) && actions.ValueKind == JsonValueKind.Array)
            {
                return actions.EnumerateArray()
                    .Select(ReadCanonicalAction)
                    .Where(action => !string.IsNullOrWhiteSpace(action.Name))
                    .ToList();
            }

            var single = ReadLenientAction(doc.RootElement);
            return string.IsNullOrWhiteSpace(single.Name) ? [] : [single];
        }
        catch
        {
            return [];
        }
    }

    private static AiPendingAction ReadCanonicalAction(JsonElement action) => new(
        action.TryGetProperty("name", out var name) ? name.GetString() ?? string.Empty : string.Empty,
        action.TryGetProperty("description", out var description) ? description.GetString() ?? string.Empty : string.Empty,
        action.TryGetProperty("arguments", out var arguments) ? arguments.Clone() : EmptyJsonObject());

    private static AiPendingAction ReadLenientAction(JsonElement action)
    {
        var name = action.TryGetProperty("name", out var nameElement)
            ? nameElement.GetString() ?? string.Empty
            : action.TryGetProperty("action", out var actionElement)
                ? actionElement.GetString() ?? string.Empty
                : string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            return new AiPendingAction(string.Empty, string.Empty, EmptyJsonObject());
        }

        var description = action.TryGetProperty("description", out var descriptionElement)
            ? descriptionElement.GetString() ?? string.Empty
            : string.Empty;

        if (action.TryGetProperty("arguments", out var arguments) && arguments.ValueKind == JsonValueKind.Object)
        {
            return new AiPendingAction(name, description, arguments.Clone());
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var property in action.EnumerateObject())
            {
                if (property.NameEquals("action") || property.NameEquals("name") || property.NameEquals("description"))
                {
                    continue;
                }

                property.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        return new AiPendingAction(name, description, JsonDocument.Parse(stream.ToArray()).RootElement.Clone());
    }

    private static IEnumerable<string> GetCandidateJsonBlocks(string text)
    {
        foreach (Match match in FencedJsonRegex().Matches(text))
        {
            yield return match.Groups["json"].Value.Trim();
        }

        var trimmed = text.Trim();
        if (LooksLikeJsonObject(trimmed))
        {
            yield return trimmed;
        }
    }

    private static bool LooksLikeJsonObject(string value) =>
        value.StartsWith('{') && value.EndsWith('}');

    private static JsonElement EmptyJsonObject() =>
        JsonDocument.Parse("{}").RootElement.Clone();

    [GeneratedRegex("```(?:json)?\\s*(?<json>[\\s\\S]*?)\\s*```", RegexOptions.IgnoreCase)]
    private static partial Regex FencedJsonRegex();

    internal readonly record struct DetailedTokenUsage(int? CachedInputTokens, int? CacheWriteTokens);
}
