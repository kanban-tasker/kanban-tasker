using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class KoraReadResultTests
{
    [Fact]
    public void Reopening_and_reapplying_message_keeps_one_read_result_and_credit_metadata()
    {
        var dto = new AiConversationMessageDto { Role = "assistant", Content = "I will look.", ChargedCredits = 9,
            Actions = [new() { Name = "search_tasks", Status = "applied", ResultContent = "Found 1 task.\n\n- [Task](/boards?workspaceId=42&taskId=61&boardId=7)", Success = true }] };
        var item = new AiChatMessageItem(dto);
        item.Apply(dto);
        Assert.Equal(dto.Actions[0].ResultContent, item.Content);
        Assert.Equal(9, item.ChargedCredits);
        dto.Actions.Add(new() { Name = "create_task", Status = "applied", ResultContent = "Created task 'Follow up'." });
        Assert.Contains("Created task 'Follow up'.", KoraReadResultContent.ForMessage(dto));
        dto.Role = "user";
        Assert.Equal(dto.Content, new AiChatMessageItem(dto).Content);
    }

    [Theory]
    [InlineData("/boards?workspaceId=42&taskId=61&boardId=7", true)]
    [InlineData("/boards?workspaceId=0&taskId=61&boardId=7", false)]
    [InlineData("/boards?workspaceId=42&taskId=999999999999&boardId=7", false)]
    [InlineData("https://evil/boards?workspaceId=42&taskId=61&boardId=7", false)]
    [InlineData("//evil/boards?workspaceId=42&taskId=61&boardId=7", false)]
    [InlineData("/boards?workspaceId=42&taskId=61&boardId=7&taskId=2", false)]
    [InlineData("/boards?workspaceId=42&taskId=61&boardId=7\n", false)]
    public void Only_exact_local_task_destinations_are_routed(string value, bool valid)
    {
        var target = KoraTaskLink.Parse(value);
        Assert.Equal(valid, target is not null);
        if (target is not null) Assert.Equal(new BoardNavigationRequest(42, 7, 61, true), target);
    }
}
