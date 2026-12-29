using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;

namespace KanbanTasker.Mcp.Mapping;

internal static class McpOutputSchemas
{
    private static readonly JsonElement ErrorSchema = JsonSerializer.Deserialize<JsonElement>("""
        {
          "anyOf": [
            {
              "type": "object",
              "properties": {
                "code": {
                  "type": "string",
                  "enum": [
                    "access_denied", "invalid_request", "conflict", "operation_result_expired",
                    "dependency_unavailable", "plan_limit", "result_too_large",
                    "operation_outcome_unknown", "operation_unavailable"
                  ]
                },
                "message": { "type": "string" }
              },
              "required": ["code", "message"],
              "additionalProperties": false
            },
            {
              "type": "object",
              "properties": {
                "code": { "type": "string", "enum": ["throttled", "admission_unavailable"] },
                "message": { "type": "string" },
                "capacityKind": { "type": "string", "enum": ["rate_limit", "concurrency_limit", "dependency_unavailable"] },
                "retryAfterMilliseconds": { "type": "integer", "minimum": 1, "maximum": 60000 }
              },
              "required": ["code", "message", "capacityKind", "retryAfterMilliseconds"],
              "additionalProperties": false
            }
          ]
        }
        """);

    public static ListToolsResult IncludeErrors(ListToolsResult catalog)
    {
        // SDK definitions may be shared across requests. Map the public contract
        // without mutating those definitions or repeatedly nesting their schemas.
        catalog.Tools = catalog.Tools.Select(tool => new Tool
        {
            Name = tool.Name,
            Title = tool.Title,
            Description = tool.Description,
            InputSchema = tool.InputSchema,
            OutputSchema = IncludeErrors(tool.OutputSchema),
            Annotations = tool.Annotations,
            Icons = tool.Icons,
            Meta = tool.Meta
        }).ToList();

        return catalog;
    }

    private static JsonElement IncludeErrors(JsonElement? schema)
    {
        var success = schema is { } value ? JsonNode.Parse(value.GetRawText()) as JsonObject : null;
        if (success is null)
        {
            throw new InvalidOperationException("A Kanban tool requires an object result schema.");
        }

        var result = new JsonObject
        {
            ["type"] = "object",
            ["anyOf"] = new JsonArray(success, JsonNode.Parse(ErrorSchema.GetRawText()))
        };

        // Preserve the SDK's root-relative definition references after composition.
        if (success.Remove("$defs", out var definitions))
        {
            result["$defs"] = definitions;
        }

        return JsonSerializer.SerializeToElement(result);
    }
}
