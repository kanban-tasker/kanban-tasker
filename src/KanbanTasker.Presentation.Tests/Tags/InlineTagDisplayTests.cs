using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class InlineTagDisplayTests
{
    [Fact]
    public void EditableMetadataAndScalarClonesKeepInlineDisplay()
    {
        var metadata = new TaskMetadataDto
        {
            Id = 1, BoardId = 2, Tags = "Exact", TagDisplay = [new(7, "Exact", 3, "Exact", "#123456")]
        };
        var task = EditableTaskMetadata.ToTask(metadata);
        var clone = EditableTaskMetadata.CloneScalars(task);

        Assert.Equal(metadata.TagDisplay, task.TagDisplay);
        Assert.Equal(metadata.TagDisplay, clone.TagDisplay);
    }

    [Fact]
    public void ListCardUsesInlineColorInsteadOfAnOlderCatalog()
    {
        var item = new TaskListItemDto
        {
            Tags = "Exact,Unknown",
            TagDisplay = [new(7, "Exact", 3, "EXACT", "#123456"), new(7, "Unknown", null, "Unknown", null)]
        };
        var card = new ListItemCard(item, new Dictionary<string, string> { ["Exact"] = "#ffffff", ["Unknown"] = "#abcdef" });

        Assert.Equal("#123456", card.TagChips[0].ColorHex);
        Assert.Equal(ListItemCard.FallbackTagColorHex, card.TagChips[1].ColorHex);
    }

    [Fact]
    public void PresentationTaskKeepsMetadataThroughEditorAndMoveCopies()
    {
        var task = new PresentationTask(new TaskDto
        {
            Id = 1, BoardId = 2, Tags = "Exact", TagDisplay = [new(7, "Exact", 3, "Exact", "#123456")]
        });
        task.Category = "Closed";

        Assert.Equal(task.TagDisplay, task.ToTaskDTO().TagDisplay);
        Assert.Equal("Closed", task.ToTaskDTO().Category);
    }
}
