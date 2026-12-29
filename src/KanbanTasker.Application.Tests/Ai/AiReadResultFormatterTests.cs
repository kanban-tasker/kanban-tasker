using KanbanTasker.Application.Ai;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Application.Tests.Ai;

public sealed class AiReadResultFormatterTests
{
    private static readonly BoardDto Board = new() { Id = 7, WorkspaceId = 42, Name = "Release" };

    [Fact]
    public void Task_result_is_useful_bounded_and_contains_only_allowlisted_fields()
    {
        var task = new TaskDto { Id = 61, BoardId = 7, Title = "Check results", Category = "Open", Description = "Do not publish description" };
        Assert.Equal("Found 1 task.\n\n- [Check results](/boards?workspaceId=42&taskId=61&boardId=7) — Release · Open",
            AiReadResultFormatter.Tasks([task], [Board], 42));
    }

    [Fact]
    public void Empty_and_many_results_are_explicit_and_never_cut_a_link()
    {
        Assert.Equal("No matching tasks found. Try a different search.", AiReadResultFormatter.Tasks([], [], 42));
        var tasks = Enumerable.Range(1, 12).Select(id => new TaskDto { Id = id, BoardId = 7, Title = new string('[', 1000), Category = new string('*', 500) }).ToList();
        var result = AiReadResultFormatter.Tasks(tasks, [Board], 42);
        Assert.Contains("Found 12 tasks.", result);
        Assert.Equal(5, result.Split("/boards?").Length - 1);
        Assert.EndsWith("Showing the first 5 of 12. Narrow your search to see other results.", result);
        Assert.True(result.Length < 4000);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(999)]
    [InlineData(0)]
    public void No_link_without_matching_trusted_workspace(int? workspaceId)
    {
        var result = AiReadResultFormatter.Tasks([new() { Id = 61, BoardId = 7, Title = "Safe", Category = "Open" }], [Board], workspaceId);
        Assert.DoesNotContain("/boards?", result);
    }

    [Fact]
    public void User_text_cannot_inject_markdown_html_images_or_destinations()
    {
        var result = AiReadResultFormatter.Tasks([new() { Id = 61, BoardId = 7, Title = "[fake](javascript:bad)\n![x](https://other) <img> &copy;", Category = "Open" }], [Board], 42);
        Assert.Contains(@"\[fake\]\(javascript\:bad\) \!\[x\]\(https\:\/\/other\) \<img\> \&copy\;", result);
        Assert.Equal(1, result.Split("/boards?").Length - 1);
        Assert.DoesNotContain("<img>", result);
    }

    [Fact]
    public void Board_lookup_returns_names_not_notes_or_raw_objects()
    {
        Assert.Equal("Found 1 board.\n\n- Release", AiReadResultFormatter.Boards([Board]));
        Assert.Equal("No boards found in this workspace.", AiReadResultFormatter.Boards([]));
    }
}
