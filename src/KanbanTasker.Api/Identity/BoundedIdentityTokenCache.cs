using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Distributed;

namespace KanbanTasker.Api.Identity;

/// <summary>Bounded admission and sanitized failures around the dedicated MSAL L2 store.</summary>
internal sealed class BoundedIdentityTokenCache : IDistributedCache, IDisposable
{
    private readonly IDistributedCache cache;
    private readonly SemaphoreSlim capacity;
    private readonly int maximumPayloadBytes;
    private readonly Func<bool> isReady;

    public BoundedIdentityTokenCache(IDistributedCache cache, int maximumPendingCommands, int maximumPayloadBytes,
        Func<bool>? isReady = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumPendingCommands);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumPayloadBytes);
        this.cache = cache;
        capacity = new SemaphoreSlim(maximumPendingCommands, maximumPendingCommands);
        this.maximumPayloadBytes = maximumPayloadBytes;
        this.isReady = isReady ?? (() => true);
    }

    public byte[]? Get(string key) => Execute(() => ValidateValue(cache.Get(HashKey(key))));

    public Task<byte[]?> GetAsync(string key, CancellationToken token = default) =>
        ExecuteAsync(async () => ValidateValue(await cache.GetAsync(HashKey(key), token)), token);

    public void Set(string key, byte[] value, DistributedCacheEntryOptions options) =>
        Execute(() =>
        {
            cache.Set(HashKey(key), RequireValue(value), options);
            return true;
        });

    public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) =>
        ExecuteAsync(async () =>
        {
            await cache.SetAsync(HashKey(key), RequireValue(value), options, token);
            return true;
        }, token);

    public void Refresh(string key) => Execute(() =>
    {
        cache.Refresh(HashKey(key));
        return true;
    });

    public Task RefreshAsync(string key, CancellationToken token = default) =>
        ExecuteAsync(async () =>
        {
            await cache.RefreshAsync(HashKey(key), token);
            return true;
        }, token);

    public void Remove(string key) => Execute(() =>
    {
        cache.Remove(HashKey(key));
        return true;
    });

    public Task RemoveAsync(string key, CancellationToken token = default) =>
        ExecuteAsync(async () =>
        {
            await cache.RemoveAsync(HashKey(key), token);
            return true;
        }, token);

    private T Execute<T>(Func<T> operation)
    {
        if (!isReady() || !capacity.Wait(0))
            throw new IdentityTokenCacheUnavailableException();

        try
        {
            return operation();
        }
        catch
        {
            throw new IdentityTokenCacheUnavailableException();
        }
        finally
        {
            capacity.Release();
        }
    }

    private async Task<T> ExecuteAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!isReady() || !await capacity.WaitAsync(0, cancellationToken))
            throw new IdentityTokenCacheUnavailableException();

        try
        {
            return await operation();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            throw new IdentityTokenCacheUnavailableException();
        }
        finally
        {
            capacity.Release();
        }
    }

    private byte[]? ValidateValue(byte[]? value)
    {
        if (value?.Length > maximumPayloadBytes) throw new IdentityTokenCacheUnavailableException();
        return value;
    }

    private byte[] RequireValue(byte[] value) => ValidateValue(value) ?? throw new IdentityTokenCacheUnavailableException();

    private static string HashKey(string key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 8_192) throw new IdentityTokenCacheUnavailableException();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    public void Dispose()
    {
        (cache as IDisposable)?.Dispose();
        capacity.Dispose();
    }
}
