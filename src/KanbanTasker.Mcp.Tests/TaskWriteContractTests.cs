using System.Text.Json;
using KanbanTasker.Mcp.Contracts;
using KanbanTasker.Mcp.Tools;
using ModelContextProtocol.Server;
using Xunit;

namespace KanbanTasker.Mcp.Tests;

public sealed class TaskWriteContractTests
{
    [Theory]
    [InlineData(nameof(TaskWriteTools.CreateTaskAsync), false)]
    [InlineData(nameof(TaskWriteTools.UpdateTaskAsync), true)]
    [InlineData(nameof(TaskWriteTools.CompleteTaskAsync), true)]
    [InlineData(nameof(TaskWriteTools.MoveTaskAsync), true)]
    public void CatalogDescribesWhetherAWriteCanChangeExistingData(string method, bool destructive)
    {
        var tool = McpServerTool.Create(typeof(TaskWriteTools).GetMethod(method)!, new TaskWriteTools(null!, null!, null!));
        Assert.Equal(destructive, tool.ProtocolTool.Annotations?.DestructiveHint);
    }

    [Fact]
    public void OmittedAndExplicitNullFieldsHaveDifferentMeaning()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var omitted = JsonSerializer.Deserialize<TaskChanges>("{}", options)!;
        var cleared = JsonSerializer.Deserialize<TaskChanges>("""{"dueAt":null,"description":null}""", options)!;

        Assert.False(omitted.HasDueAt);
        Assert.False(omitted.HasDescription);
        Assert.False(omitted.HasReminderOffsetMinutes);
        Assert.True(cleared.HasDueAt);
        Assert.Null(cleared.DueAt);
        Assert.True(cleared.HasDescription);
        Assert.Null(cleared.Description);
        Assert.False(cleared.HasTitle);
        Assert.False(cleared.HasReminderOffsetMinutes);
    }

    [Fact]
    public void EditSchemaContainsOnlySupportedFieldsAndNoPresenceFlags()
    {
        var tool = McpServerTool.Create(typeof(TaskWriteTools).GetMethod(nameof(TaskWriteTools.UpdateTaskAsync))!,
            new TaskWriteTools(null!, null!, null!));
        var request = tool.ProtocolTool.InputSchema.GetProperty("properties").GetProperty("request");
        var changes = request.GetProperty("properties").GetProperty("changes").GetProperty("properties");

        Assert.Equal(new[] { "description", "dueAt", "endAt", "reminderOffsetMinutes", "startAt", "title" },
            changes.EnumerateObject().Select(property => property.Name).Order());
        Assert.False(tool.ProtocolTool.Annotations?.ReadOnlyHint);
        Assert.True(tool.ProtocolTool.Annotations?.IdempotentHint);
    }
}
