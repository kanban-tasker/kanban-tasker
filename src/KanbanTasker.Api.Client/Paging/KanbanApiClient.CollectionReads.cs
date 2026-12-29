using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    // Complete-catalog workflows use the same transport contract as incremental UI reads.
    // Never publish a partial or mixed-revision catalog as a successful complete read.
    private static async Task<IReadOnlyList<T>> ReadCompleteCollectionAsync<T>(
        Func<PageRequest, Task<PageDto<T>>> read,
        CancellationToken cancellationToken)
    {
        List<T> items = [];
        HashSet<string> continuations = new(StringComparer.Ordinal);
        string? cursor = null;
        string? version = null;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await read(new() { PageSize = 100, Cursor = cursor });
            if (page.IsAnchoredWindow || page.Items is null || page.Items.Count > 100 || string.IsNullOrWhiteSpace(page.CollectionVersion)
                || (version is not null && page.CollectionVersion != version))
                throw new InvalidDataException("The collection response is invalid or changed during the read.");

            version = page.CollectionVersion;
            items.AddRange(page.Items);
            cursor = page.NextCursor;
            if (cursor is not null && (string.IsNullOrWhiteSpace(cursor) || !continuations.Add(cursor)))
                throw new InvalidDataException("The collection continuation did not advance.");
        } while (cursor is not null);

        cancellationToken.ThrowIfCancellationRequested();
        return items;
    }
}
