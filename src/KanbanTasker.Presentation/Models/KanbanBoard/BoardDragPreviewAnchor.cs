namespace KanbanTasker.Presentation.Models.KanbanBoard;

/// <summary>Neighbor identities keep a visual slot stable across retained-window changes.</summary>
public sealed record BoardDragPreviewAnchor(string? BeforeId, string? AfterId)
{
    public static BoardDragPreviewAnchor Capture(IReadOnlyList<string> ids, int index) =>
        new(index < ids.Count ? ids[index] : null, index > 0 ? ids[index - 1] : null);

    public int? Resolve(IReadOnlyList<string> ids)
    {
        if (BeforeId is null)
            return ids.Count == 0 ? (AfterId is null ? 0 : null)
                : ids[^1] == AfterId ? ids.Count : null;

        for (var index = 0; index < ids.Count; index++)
        {
            if (ids[index] != BeforeId) continue;
            // A preceding page may reveal a neighbor before a former window-head slot.
            return AfterId is null || (index > 0 && ids[index - 1] == AfterId) ? index : null;
        }
        return null;
    }
}
