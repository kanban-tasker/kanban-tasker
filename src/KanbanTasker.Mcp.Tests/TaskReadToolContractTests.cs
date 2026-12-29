using KanbanTasker.Mcp.Tools;
using ModelContextProtocol.Server;
using Xunit;

namespace KanbanTasker.Mcp.Tests;

public sealed class TaskReadToolContractTests
{
    [Theory]
    [InlineData(nameof(TaskReadTools.GetTaskAsync), "get_task", "workspaceId,taskId")]
    [InlineData(nameof(TaskReadTools.SearchTasksAsync), "search_tasks", "workspaceId,query,pageSize,cursor")]
    public void ReadToolsExposeSelectorsAndNeverIdentity(string method, string name, string expectedParameters)
    {
        var tool = McpServerTool.Create(typeof(TaskReadTools).GetMethod(method)!, new TaskReadTools(null!, null!, null!));
        var definition = tool.ProtocolTool;
        var parameters = definition.InputSchema.GetProperty("properties")
            .EnumerateObject().Select(property => property.Name).Order().ToArray();

        Assert.Equal(name, definition.Name);
        Assert.Equal(expectedParameters.Split(',').Order(), parameters);
        Assert.True(definition.Annotations?.ReadOnlyHint);
        Assert.False(definition.Annotations?.DestructiveHint);
    }
}
