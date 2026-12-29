namespace KanbanTasker.Application.DelegatedAccess;

public sealed record DelegatedReadCursor(
    int UserProfileId,
    string ClientId,
    string GrantId,
    string Resource,
    string Operation,
    int WorkspaceId,
    string Query,
    int PageSize,
    int AfterId,
    string? CollectionCursor = null);

public interface IDelegatedReadCursorCodec
{
    string Protect(DelegatedReadCursor cursor);
    DelegatedReadCursor Unprotect(string cursor);
}

public sealed class DelegatedRequestException : Exception
{
    public DelegatedRequestException() : base("The delegated request is invalid or its cursor has expired.")
    {
    }
}

public sealed class DelegatedReadPaging(IDelegatedReadCursorCodec codec)
{
    public DelegatedReadCursor Read(DelegatedExecutionContext context, string operation, int workspaceId,
        string query, int pageSize, string? cursor)
    {
        if (pageSize is < 1 or > 100 || query is null || query.Length > 200)
        {
            throw new DelegatedRequestException();
        }

        var binding = new DelegatedReadCursor(context.UserProfileId, context.ClientId, context.GrantId,
            context.Resource, operation, workspaceId, query, pageSize, 0);
        if (cursor is null)
        {
            return binding;
        }

        var restored = codec.Unprotect(cursor);
        var hasPosition = restored.AfterId > 0 && restored.CollectionCursor is null;
        var hasCollectionCursor = restored.AfterId == 0 && !string.IsNullOrEmpty(restored.CollectionCursor);
        if ((!hasPosition && !hasCollectionCursor) ||
            (restored with { AfterId = 0, CollectionCursor = null }) != binding)
        {
            throw new DelegatedRequestException();
        }

        return restored;
    }

    public string Next(DelegatedReadCursor page, int lastId) => codec.Protect(page with { AfterId = lastId });

    public string NextCollection(DelegatedReadCursor page, string collectionCursor)
        => codec.Protect(page with { CollectionCursor = collectionCursor });
}
