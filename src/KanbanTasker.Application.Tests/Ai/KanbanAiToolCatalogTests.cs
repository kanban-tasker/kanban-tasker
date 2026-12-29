using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Ai;
using System.Text.Json;
using Xunit;

namespace KanbanTasker.Application.Tests.Ai;

public sealed class KanbanAiToolCatalogTests
{
    [Fact]
    public void GetTools_AllToolsExposeStrictObjectSchemas()
    {
        var subject = new KanbanAiToolCatalog();

        foreach (var tool in subject.GetTools())
        {
            AssertStrictObjectSchema(tool);
            AiToolParameterSchemas.EnsureStrictObjectSchema(tool);
        }
    }

    [Fact]
    public void GetTools_PostTaskActivityUpdate_ExposesTaskAndBodySchema()
    {
        var subject = new KanbanAiToolCatalog();

        var tool = subject.GetTools().Single(item => item.Name == "post_task_activity_update");
        Assert.Equal("object", tool.ParametersSchema.GetProperty("type").GetString());
        Assert.False(tool.ParametersSchema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal("integer", tool.ParametersSchema.GetProperty("properties").GetProperty("taskId").GetProperty("type").GetString());
        Assert.Equal("string", tool.ParametersSchema.GetProperty("properties").GetProperty("body").GetProperty("type").GetString());

        var required = tool.ParametersSchema.GetProperty("required").EnumerateArray().Select(item => item.GetString()).ToArray();
        Assert.Contains("taskId", required);
        Assert.Contains("body", required);
    }

    [Fact]
    public void GetTools_DeleteTaskActivityUpdate_ExposesTaskAndActivitySchema()
    {
        var subject = new KanbanAiToolCatalog();

        var tool = subject.GetTools().Single(item => item.Name == "delete_task_activity_update");
        Assert.Equal("object", tool.ParametersSchema.GetProperty("type").GetString());
        Assert.False(tool.ParametersSchema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal("integer", tool.ParametersSchema.GetProperty("properties").GetProperty("taskId").GetProperty("type").GetString());
        Assert.Equal("integer", tool.ParametersSchema.GetProperty("properties").GetProperty("activityId").GetProperty("type").GetString());

        var required = tool.ParametersSchema.GetProperty("required").EnumerateArray().Select(item => item.GetString()).ToArray();
        Assert.Contains("taskId", required);
        Assert.Contains("activityId", required);
    }

    [Fact]
    public void EnsureStrictObjectSchema_RejectsLooseFallbackSchema()
    {
        using var schema = JsonDocument.Parse("""{ "type": "object", "additionalProperties": true }""");
        var tool = new AiToolDefinition("bad_tool", "Bad schema.", schema.RootElement.Clone());

        var error = Assert.Throws<InvalidOperationException>(() => AiToolParameterSchemas.EnsureStrictObjectSchema(tool));

        Assert.Contains("additionalProperties", error.Message);
    }

    private static void AssertStrictObjectSchema(AiToolDefinition tool)
    {
        Assert.Equal("object", tool.ParametersSchema.GetProperty("type").GetString());
        Assert.False(tool.ParametersSchema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(JsonValueKind.Object, tool.ParametersSchema.GetProperty("properties").ValueKind);
        Assert.Equal(JsonValueKind.Array, tool.ParametersSchema.GetProperty("required").ValueKind);

        var required = tool.ParametersSchema.GetProperty("required")
            .EnumerateArray()
            .Select(item => item.GetString())
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var property in tool.ParametersSchema.GetProperty("properties").EnumerateObject())
        {
            Assert.Contains(property.Name, required);
        }
    }
}
