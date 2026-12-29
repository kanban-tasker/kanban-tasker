using System.Text.Json;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Ai;
using Xunit;

namespace KanbanTasker.Application.Tests.Ai;

public sealed class AiToolCallWorkspaceScopeTests
{
    [Fact]
    public void Apply_replaces_model_supplied_workspace_with_trusted_workspace()
    {
        var call = new AiToolCall(
            "create_task",
            JsonSerializer.SerializeToElement(new
            {
                workspaceId = 999,
                boardId = 12,
                title = "Scoped task"
            }));

        var scoped = AiToolCallWorkspaceScope.Apply(call, 42);

        Assert.Equal(42, scoped.Arguments.GetProperty("workspaceId").GetInt32());
        Assert.Equal(12, scoped.Arguments.GetProperty("boardId").GetInt32());
        Assert.Equal("Scoped task", scoped.Arguments.GetProperty("title").GetString());
    }
}
