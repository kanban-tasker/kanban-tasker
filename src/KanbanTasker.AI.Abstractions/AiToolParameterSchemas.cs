using System.Text.Json;

namespace KanbanTasker.AI.Abstractions;

public static class AiToolParameterSchemas
{
    public static JsonElement EmptyObject() => Parse(
        """
        {
          "type": "object",
          "properties": {},
          "required": [],
          "additionalProperties": false
        }
        """);

    public static JsonElement ListBoards() => Parse(
        """
        {
          "type": "object",
          "properties": {
            "query": {
              "type": [ "string", "null" ],
              "description": "Optional board name or notes search. Use null to list the first matching boards; narrow the search when more matches exist."
            }
          },
          "required": [ "query" ],
          "additionalProperties": false
        }
        """);

    public static JsonElement SearchTasks() => Parse(
        """
        {
          "type": "object",
          "properties": {
            "query": {
              "type": "string",
              "description": "Search text to match against task titles, descriptions, tags, boards, and columns."
            }
          },
          "required": [ "query" ],
          "additionalProperties": false
        }
        """);

    public static JsonElement CreateTask() => Parse(
        """
        {
          "type": "object",
          "properties": {
            "boardId": {
              "type": "integer",
              "description": "The board id where the task should be created."
            },
            "category": {
              "type": "string",
              "description": "The target column/category name for the new task."
            },
            "title": {
              "type": "string",
              "description": "The task title."
            },
            "description": {
              "type": [ "string", "null" ],
              "description": "Optional task description."
            }
          },
          "required": [ "boardId", "category", "title", "description" ],
          "additionalProperties": false
        }
        """);

    public static JsonElement MoveTask() => Parse(
        """
        {
          "type": "object",
          "properties": {
            "taskId": {
              "type": "integer",
              "description": "The task id to move."
            },
            "category": {
              "type": "string",
              "description": "The target column/category name."
            },
            "beforeTaskId": {
              "type": [ "integer", "null" ],
              "description": "Optional task id to place this task before."
            },
            "afterTaskId": {
              "type": [ "integer", "null" ],
              "description": "Optional task id to place this task after."
            }
          },
          "required": [ "taskId", "category", "beforeTaskId", "afterTaskId" ],
          "additionalProperties": false
        }
        """);

    public static JsonElement TaskIdOnly(string description) => Parse(
        $$"""
        {
          "type": "object",
          "properties": {
            "taskId": {
              "type": "integer",
              "description": {{JsonSerializer.Serialize(description)}}
            }
          },
          "required": [ "taskId" ],
          "additionalProperties": false
        }
        """);

    public static JsonElement AddStep() => Parse(
        """
        {
          "type": "object",
          "properties": {
            "taskId": {
              "type": "integer",
              "description": "The task id that should receive the checklist step."
            },
            "title": {
              "type": "string",
              "description": "The checklist step title."
            }
          },
          "required": [ "taskId", "title" ],
          "additionalProperties": false
        }
        """);

    public static JsonElement CompleteStep() => Parse(
        """
        {
          "type": "object",
          "properties": {
            "taskId": {
              "type": "integer",
              "description": "The task id that owns the checklist step."
            },
            "stepId": {
              "type": "integer",
              "description": "The checklist step id to update."
            },
            "isComplete": {
              "type": "boolean",
              "description": "Whether the step should be marked complete."
            }
          },
          "required": [ "taskId", "stepId", "isComplete" ],
          "additionalProperties": false
        }
        """);

    public static JsonElement PostTaskActivityUpdate() => Parse(
        """
        {
          "type": "object",
          "properties": {
            "taskId": {
              "type": "integer",
              "description": "The Kanban task id to receive the activity update."
            },
            "body": {
              "type": "string",
              "description": "The task activity update text to post."
            }
          },
          "required": [ "taskId", "body" ],
          "additionalProperties": false
        }
        """);

    public static JsonElement DeleteTaskActivityUpdate() => Parse(
        """
        {
          "type": "object",
          "properties": {
            "taskId": {
              "type": "integer",
              "description": "The Kanban task id that owns the activity update."
            },
            "activityId": {
              "type": "integer",
              "description": "The task activity update id to delete."
            }
          },
          "required": [ "taskId", "activityId" ],
          "additionalProperties": false
        }
        """);

    public static void EnsureStrictObjectSchema(AiToolDefinition tool)
    {
        if (tool.ParametersSchema.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException($"AI tool '{tool.Name}' parameters must be a JSON object schema.");
        }

        EnsureStrictObjectSchema(tool.Name, tool.ParametersSchema, "$");
    }

    private static void EnsureStrictObjectSchema(string toolName, JsonElement schema, string path)
    {
        if (!IsObjectSchema(schema))
        {
            return;
        }

        if (!schema.TryGetProperty("additionalProperties", out var additionalProperties)
            || additionalProperties.ValueKind != JsonValueKind.False)
        {
            throw new InvalidOperationException(
                $"AI tool '{toolName}' object schema at '{path}' must set additionalProperties to false.");
        }

        if (!schema.TryGetProperty("required", out var required) || required.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException(
                $"AI tool '{toolName}' object schema at '{path}' must include a required array.");
        }

        var requiredNames = required.EnumerateArray()
            .Select(item => item.GetString())
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .ToHashSet(StringComparer.Ordinal);

        if (schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in properties.EnumerateObject())
            {
                if (!requiredNames.Contains(property.Name))
                {
                    throw new InvalidOperationException(
                        $"AI tool '{toolName}' property '{property.Name}' at '{path}' must be listed in required.");
                }

                EnsureStrictObjectSchema(toolName, property.Value, $"{path}.properties.{property.Name}");
            }
        }
    }

    private static bool IsObjectSchema(JsonElement schema)
    {
        if (!schema.TryGetProperty("type", out var type))
        {
            return false;
        }

        return type.ValueKind switch
        {
            JsonValueKind.String => string.Equals(type.GetString(), "object", StringComparison.Ordinal),
            JsonValueKind.Array => type.EnumerateArray().Any(item =>
                item.ValueKind == JsonValueKind.String
                && string.Equals(item.GetString(), "object", StringComparison.Ordinal)),
            _ => false
        };
    }

    private static JsonElement Parse(string schema) =>
        JsonDocument.Parse(schema).RootElement.Clone();
}
