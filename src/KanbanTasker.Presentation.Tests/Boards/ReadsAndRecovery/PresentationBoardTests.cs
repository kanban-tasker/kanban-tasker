using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class PresentationBoardTests
{
    [Fact]
    public void DisplayName_UsesDefensiveFallbackForMalformedBoardName()
    {
        var board = new PresentationBoard(new BoardDto { Name = " \t\r\n " });

        Assert.Equal("Untitled board", board.DisplayName);
    }

    [Fact]
    public void DisplayName_TrimsValidBoardName()
    {
        var board = new PresentationBoard(new BoardDto { Name = "  Roadmap  " });

        Assert.Equal("Roadmap", board.DisplayName);
    }
}
