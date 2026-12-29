using KanbanTasker.Mcp.Tools;
using ModelContextProtocol.Server;
using Xunit;

namespace KanbanTasker.Mcp.Tests;

public sealed class WorkspaceToolContractTests
{
    [Fact]
    public void WorkspaceSchemaExposesOnlyPagingInputs()
    {
        var tool = McpServerTool.Create(typeof(WorkspaceTools).GetMethod(nameof(WorkspaceTools.ListWorkspacesAsync))!,
            new WorkspaceTools(null!, null!));
        var definition = tool.ProtocolTool;
        var parameters = definition.InputSchema.GetProperty("properties")
            .EnumerateObject().Select(property => property.Name).Order().ToArray();

        Assert.Equal("list_workspaces", definition.Name);
        Assert.Equal(["cursor", "pageSize"], parameters);
        Assert.True(definition.Annotations?.ReadOnlyHint);
        Assert.False(definition.Annotations?.DestructiveHint);
    }
}
