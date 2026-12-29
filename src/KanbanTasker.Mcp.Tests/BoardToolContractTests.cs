using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Mcp.Tools;
using ModelContextProtocol.Server;
using Xunit;

namespace KanbanTasker.Mcp.Tests;

public sealed class BoardToolContractTests
{
    [Theory]
    [InlineData(nameof(BoardTools.ListBoardsAsync), "list_boards", "workspaceId,pageSize,cursor")]
    [InlineData(nameof(BoardTools.GetBoardAsync), "get_board", "workspaceId,boardId,pageSize,cursor")]
    public void SdkSchemaContainsSelectorsButNeverAuthority(string method, string name, string expectedParameters)
    {
        var instance = new BoardTools(null!, new MissingContext());
        var tool = McpServerTool.Create(typeof(BoardTools).GetMethod(method)!, instance);
        var definition = tool.ProtocolTool;
        var parameters = definition.InputSchema.GetProperty("properties")
            .EnumerateObject().Select(property => property.Name).Order().ToArray();

        Assert.Equal(name, definition.Name);
        Assert.Equal(expectedParameters.Split(',').Order(), parameters);
        Assert.True(definition.Annotations?.ReadOnlyHint);
        Assert.False(definition.Annotations?.DestructiveHint);
        Assert.DoesNotContain("userProfileId", parameters);
        Assert.DoesNotContain("grantId", parameters);
        Assert.DoesNotContain("cancellationToken", parameters);
    }

    [Fact]
    public async Task MissingDelegatedContextCannotFallBackToAnAppIdentity()
    {
        var tools = new BoardTools(null!, new MissingContext());

        await Assert.ThrowsAsync<DelegatedAccessDeniedException>(() =>
            tools.GetBoardAsync(1, 2, CancellationToken.None));
    }

    private sealed class MissingContext : IDelegatedExecutionContextAccessor
    {
        public DelegatedExecutionContext GetRequiredContext()
        {
            throw new DelegatedAccessDeniedException();
        }
    }
}
