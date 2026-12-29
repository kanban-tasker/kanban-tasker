namespace KanbanTasker.DataAccess.Repositories.Contracts;

public sealed record SharedTokenExpiration(DateTime? AbsoluteUtc, long? AbsoluteRelativeMilliseconds, long? SlidingMilliseconds);

public interface IIdentityTokenRepository
{
    byte[]? Get(string key);

    Task<byte[]?> GetAsync(string key, CancellationToken cancellationToken);

    void Set(string key, byte[] value, SharedTokenExpiration expiration);

    Task SetAsync(string key, byte[] value, SharedTokenExpiration expiration, CancellationToken cancellationToken);

    void Remove(string key);

    Task RemoveAsync(string key, CancellationToken cancellationToken);
}
