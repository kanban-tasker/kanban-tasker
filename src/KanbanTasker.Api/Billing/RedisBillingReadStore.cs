using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using StackExchange.Redis;

namespace KanbanTasker.Api.Billing;

internal enum SharedBillingReadState { Pending, Value, Owner }

internal sealed record SharedBillingRead(SharedBillingReadState State, byte[]? Value = null);

/// <summary>Replaceable cached reads and fenced refill ownership, never financial state.</summary>
internal sealed class RedisBillingReadStore : IBillingReadStore
{
    private readonly IConnectionMultiplexer connection;
    private readonly SemaphoreSlim commands;
    private readonly string keyPrefix;
    private readonly int maximumPayloadBytes;
    private readonly int maximumCommands;

    public RedisBillingReadStore(
        IConnectionMultiplexer connection,
        string environment,
        string deployment,
        int maximumPayloadBytes = 262_144,
        int maximumCommands = 128)
    {
        if (!IsName(environment) || !IsName(deployment))
        {
            throw new ArgumentException("A bounded environment and deployment namespace is required.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(maximumPayloadBytes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumPayloadBytes, 1_048_576);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumCommands, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumCommands, 1024);
        this.connection = connection;
        this.maximumPayloadBytes = maximumPayloadBytes;
        this.maximumCommands = maximumCommands;
        commands = new SemaphoreSlim(maximumCommands, maximumCommands);
        keyPrefix = $"kanban:{environment}:{deployment}:billing-read:v1:";
    }

    public async Task<byte[]?> ReadFreshAsync(string key, CancellationToken cancellationToken) =>
        (byte[]?)await EvaluateAsync(ReadFreshScript, key, [maximumPayloadBytes], cancellationToken);

    public async Task<SharedBillingRead> ReadOrClaimAsync(
        string key, Guid owner, TimeSpan lease, bool forceRefresh, CancellationToken cancellationToken)
    {
        var leaseMilliseconds = BoundedMilliseconds(lease, 300_000);
        var result = (RedisResult[]?)await EvaluateAsync(ReadScript, key,
            [Owner(owner), leaseMilliseconds, forceRefresh ? 1 : 0, maximumPayloadBytes], cancellationToken)
            ?? throw new InvalidOperationException("The shared Billing cache returned an invalid result.");
        if (result.Length != 2) throw new InvalidOperationException("The shared Billing cache returned an invalid result.");
        return (int)result[0] switch
        {
            0 => new(SharedBillingReadState.Pending),
            1 => new(SharedBillingReadState.Value, (byte[]?)result[1]),
            2 => new(SharedBillingReadState.Owner),
            _ => throw new InvalidOperationException("The shared Billing cache returned an invalid state.")
        };
    }

    public async Task<bool> PublishAsync(
        string key, Guid owner, byte[] value, TimeSpan ttl, CancellationToken cancellationToken)
    {
        if (value.Length is 0 || value.Length > maximumPayloadBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "The cached Billing payload exceeds its bound.");
        }

        return (int)await EvaluateAsync(PublishScript, key,
            [Owner(owner), value, BoundedMilliseconds(ttl, 3_600_000), maximumPayloadBytes], cancellationToken) == 1;
    }

    public async Task<bool> AbandonAsync(string key, Guid owner, CancellationToken cancellationToken) =>
        (int)await EvaluateAsync(AbandonScript, key, [Owner(owner)], cancellationToken) == 1;

    internal RedisKey StorageKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 2048)
        {
            throw new ArgumentException("A bounded, generation-qualified Billing cache key is required.", nameof(key));
        }

        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        // Each script uses exactly one key, including under Redis Cluster.
        return keyPrefix + "{" + digest + "}";
    }

    private async Task<RedisResult> EvaluateAsync(string script, string key, RedisValue[] arguments, CancellationToken cancellationToken)
    {
        var storageKey = StorageKey(key);
        if (!await commands.WaitAsync(0, cancellationToken))
        {
            throw new InvalidOperationException("Shared Billing cache command capacity is exhausted.");
        }

        try
        {
            if (!connection.IsConnected || connection.GetCounters().TotalOutstanding >= maximumCommands)
            {
                throw new InvalidOperationException("Shared Billing cache transport is unavailable.");
            }

            // Composition must provide a dedicated FailFast transport with bounded
            // command deadlines. Retain admission until that command actually ends.
            var result = await connection.GetDatabase().ScriptEvaluateAsync(script, [storageKey], arguments, CommandFlags.DemandMaster);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            commands.Release();
        }
    }

    private static string Owner(Guid owner) => owner != Guid.Empty
        ? owner.ToString("N") : throw new ArgumentException("A fresh refill owner is required.", nameof(owner));

    private static long BoundedMilliseconds(TimeSpan duration, long maximum)
    {
        if (duration.TotalMilliseconds < 1 || duration.TotalMilliseconds > maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(duration));
        }

        return (long)Math.Ceiling(duration.TotalMilliseconds);
    }

    private static bool IsName(string value) => Regex.IsMatch(value, "^[a-zA-Z0-9_-]{1,64}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private const string ReadFreshScript = """
        local stamp = redis.call('TIME')
        local now = tonumber(stamp[1]) * 1000 + math.floor(tonumber(stamp[2]) / 1000)
        local expires = tonumber(redis.call('HGET', KEYS[1], 'expires') or '0')
        if expires <= now then return false end
        local size = redis.call('HSTRLEN', KEYS[1], 'value')
        if size < 1 or size > tonumber(ARGV[1]) then
            return redis.error_reply('The shared Billing cache returned an invalid payload.')
        end
        return redis.call('HGET', KEYS[1], 'value')
        """;

    private const string ReadScript = """
        local stamp = redis.call('TIME')
        local now = tonumber(stamp[1]) * 1000 + math.floor(tonumber(stamp[2]) / 1000)
        local untilTime = tonumber(redis.call('HGET', KEYS[1], 'lease') or '0')
        local active = untilTime > now
        if tonumber(ARGV[3]) == 1 then
            if active and redis.call('HGET', KEYS[1], 'refresh') == '1' then return {0, ''} end
        else
            local expires = tonumber(redis.call('HGET', KEYS[1], 'expires') or '0')
            local size = redis.call('HSTRLEN', KEYS[1], 'value')
            if expires > now and size > 0 and size <= tonumber(ARGV[4]) then
                return {1, redis.call('HGET', KEYS[1], 'value')}
            end
            if active then return {0, ''} end
        end
        redis.call('DEL', KEYS[1])
        redis.call('HSET', KEYS[1], 'owner', ARGV[1], 'lease', now + tonumber(ARGV[2]), 'refresh', ARGV[3])
        redis.call('PEXPIRE', KEYS[1], ARGV[2])
        return {2, ''}
        """;

    private const string PublishScript = """
        local stamp = redis.call('TIME')
        local now = tonumber(stamp[1]) * 1000 + math.floor(tonumber(stamp[2]) / 1000)
        if redis.call('HGET', KEYS[1], 'owner') ~= ARGV[1] then return 0 end
        if tonumber(redis.call('HGET', KEYS[1], 'lease') or '0') <= now then return 0 end
        if string.len(ARGV[2]) == 0 or string.len(ARGV[2]) > tonumber(ARGV[4]) then return 0 end
        redis.call('HSET', KEYS[1], 'value', ARGV[2], 'expires', now + tonumber(ARGV[3]))
        redis.call('HDEL', KEYS[1], 'owner', 'lease', 'refresh')
        redis.call('PEXPIRE', KEYS[1], ARGV[3])
        return 1
        """;

    private const string AbandonScript = """
        local stamp = redis.call('TIME')
        local now = tonumber(stamp[1]) * 1000 + math.floor(tonumber(stamp[2]) / 1000)
        if redis.call('HGET', KEYS[1], 'owner') ~= ARGV[1] then return 0 end
        if tonumber(redis.call('HGET', KEYS[1], 'lease') or '0') <= now then return 0 end
        return redis.call('DEL', KEYS[1])
        """;
}
