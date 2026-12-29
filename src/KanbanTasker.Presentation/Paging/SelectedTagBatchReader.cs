using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.Paging;

/// <summary>Resolves only displayed/draft names, never enumerates the workspace catalog.</summary>
public static class SelectedTagBatchReader
{
    public static async Task<IReadOnlyList<TaskTagDto>> ReadAsync(IEnumerable<string> names, int workspaceId,
        Func<string, CancellationToken, Task<TagSelectionDto>> read, CancellationToken cancellationToken)
    {
        var tags = new List<TaskTagDto>();
        string? version = null;
        foreach (var batch in Batches(names))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await read(string.Join(',', batch), cancellationToken);
            if (string.IsNullOrEmpty(result.CollectionVersion) || version is not null && version != result.CollectionVersion)
                throw new InvalidOperationException("Tag colors changed while loading. Refresh the view.");
            version = result.CollectionVersion;
            if (result.Items.Count != batch.Length || result.Items.Where((item, index) => item.Name != batch[index]).Any()
                || result.Items.Any(item => item.Selected is { } selected && (selected.Id <= 0 || selected.WorkspaceId != workspaceId)))
                throw new InvalidDataException("The selected tag lookup did not match the requested names.");
            tags.AddRange(result.Items.Where(item => item.Selected is not null).Select(item => item.Selected!));
        }
        return tags.DistinctBy(tag => tag.Id).ToArray();
    }

    private static IEnumerable<string[]> Batches(IEnumerable<string> names)
    {
        var batch = new List<string>();
        var length = 0;
        foreach (var name in names.Select(value => value.Trim()).Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (name.Length > 2000 || name.Contains(',')) throw new InvalidDataException("The selected tag name exceeds the supported lookup format.");
            var addition = name.Length + (batch.Count == 0 ? 0 : 1);
            if (length + addition > 2000 || batch.Count == 1000)
            {
                yield return batch.ToArray();
                batch.Clear();
                length = 0;
            }
            length += name.Length + (batch.Count == 0 ? 0 : 1);
            batch.Add(name);
        }
        if (batch.Count > 0) yield return batch.ToArray();
    }
}
