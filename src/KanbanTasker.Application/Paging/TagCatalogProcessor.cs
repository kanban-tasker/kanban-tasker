using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Application.Paging;

public sealed class TagCatalogProcessor(ITagCatalogRepository repository)
{
    private static readonly string[] Colors =
    [
        "#0C66E4", "#22A06B", "#F5CD47", "#FEA362", "#F87168",
        "#9F8FEF", "#579DFF", "#60C6D2", "#94C748", "#E774BB"
    ];

    public Task<TagCatalogBatchOutcome> AdvanceAsync(int workspaceId, int batchSize, CancellationToken cancellationToken) =>
        repository.AdvanceAsync(workspaceId, batchSize, ParseNames, cancellationToken);

    private static IReadOnlyList<TagCatalogName> ParseNames(string tags) => tags
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase)
        .Select(name => new TagCatalogName(name, name.ToUpperInvariant(),
            Colors[Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(name) % Colors.Length)])).ToArray();
}
