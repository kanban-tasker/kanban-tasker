using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class SelectedTagBatchReaderTests
{
    [Fact]
    public async Task LargeDisplayedSelectionUsesBoundedExactBatchesWithoutCatalogTraversal()
    {
        var names = Enumerable.Range(1, 400).Select(index => $"Selected tag {index}").ToArray();
        var calls = 0;
        var tags = await SelectedTagBatchReader.ReadAsync(names, 7, (csv, _) =>
        {
            calls++;
            Assert.InRange(csv.Length, 1, 2000);
            return Task.FromResult(new TagSelectionDto("1", csv.Split(',').Select(name => new SelectedTagDto(name,
                new TaskTagDto { Id = Array.IndexOf(names, name) + 1, WorkspaceId = 7, Name = name })).ToArray()));
        }, default);
        Assert.True(calls > 1);
        Assert.Equal(400, tags.Count);
    }

    [Fact]
    public async Task ChangedRevisionNeverPublishesMixedColorSnapshot()
    {
        var calls = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => SelectedTagBatchReader.ReadAsync(
            [new string('a', 1100), new string('b', 1100)], 7, (csv, _) => Task.FromResult(
                new TagSelectionDto((++calls).ToString(), [new(csv, null)])), default));
    }

    [Fact]
    public async Task ForeignSelectedIdentityIsRejected()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => SelectedTagBatchReader.ReadAsync(["Tag"], 7,
            (_, _) => Task.FromResult(new TagSelectionDto("1", [new("Tag", new() { Id = 1, WorkspaceId = 8 })])), default));
    }
}
