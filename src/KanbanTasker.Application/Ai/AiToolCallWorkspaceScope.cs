using System.Text.Json;
using KanbanTasker.AI.Abstractions;

namespace KanbanTasker.Application.Ai;

public static class AiToolCallWorkspaceScope
{
    public static AiToolCall Apply(AiToolCall call, int workspaceId)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            if (call.Arguments.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in call.Arguments.EnumerateObject())
                {
                    if (!property.NameEquals("workspaceId"))
                    {
                        property.WriteTo(writer);
                    }
                }
            }

            writer.WriteNumber("workspaceId", workspaceId);
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return call with { Arguments = document.RootElement.Clone() };
    }
}
