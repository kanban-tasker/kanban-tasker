using KanbanTasker.Shared.Models.Common;
using Xunit;

namespace KanbanTasker.Application.Tests.Kanban;

public sealed class BoardInputPolicyTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \t")]
    public void Validate_RejectsMissingNames(string? name)
    {
        var result = BoardInputPolicy.Validate(name, "Description");

        Assert.False(result.IsValid);
        Assert.Equal(BoardInputPolicy.NameRequiredCode, result.ErrorCode);
    }

    [Fact]
    public void Validate_TrimsValidInput()
    {
        var result = BoardInputPolicy.Validate("  Project roadmap  ", "  Planning notes  ");

        Assert.True(result.IsValid);
        Assert.Equal("Project roadmap", result.Name);
        Assert.Equal("Planning notes", result.Description);
    }

    [Fact]
    public void Validate_EnforcesSupportedLengths()
    {
        Assert.True(BoardInputPolicy.Validate(
            new string('n', BoardInputPolicy.MaximumNameLength),
            new string('d', BoardInputPolicy.MaximumDescriptionLength)).IsValid);

        Assert.Equal(
            BoardInputPolicy.NameTooLongCode,
            BoardInputPolicy.Validate(new string('n', BoardInputPolicy.MaximumNameLength + 1), null).ErrorCode);
        Assert.Equal(
            BoardInputPolicy.DescriptionTooLongCode,
            BoardInputPolicy.Validate("Board", new string('d', BoardInputPolicy.MaximumDescriptionLength + 1)).ErrorCode);
    }

    [Fact]
    public void ValidateImport_RepairsBlankNamesButStillRejectsMalformedLengths()
    {
        var repaired = BoardInputPolicy.ValidateImport("  ", null);

        Assert.True(repaired.IsValid);
        Assert.Equal(BoardInputPolicy.UntitledBoardName, repaired.Name);
        Assert.Equal(
            BoardInputPolicy.NameTooLongCode,
            BoardInputPolicy.ValidateImport(new string('n', BoardInputPolicy.MaximumNameLength + 1), null).ErrorCode);
    }
}
