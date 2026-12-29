namespace KanbanTasker.Api.RateLimiting;

internal static class RedisFixedWindowScript
{
    // Each cluster-routable shard is one persistent hash containing both its
    // recovery marker and counters. Whole-key loss cannot look like a new caller.
    // Expired callers are reclaimed incrementally; live counters are never evicted.
    internal const string Acquire = """
        local key = KEYS[1]
        local clock = redis.call('TIME')
        local now = tonumber(clock[1]) * 1000 + math.floor(tonumber(clock[2]) / 1000)
        local limit = tonumber(ARGV[2])
        local window = tonumber(ARGV[3])
        local capacity = tonumber(ARGV[4])
        local prepare = ARGV[5] == '1'
        local recovery = tonumber(ARGV[6])
        local fingerprint = ARGV[2] .. ':' .. ARGV[3] .. ':' .. ARGV[4] .. ':' .. ARGV[6]

        if redis.call('EXISTS', key) == 0 then
            redis.call('HSET', key, '!format', '1', '!policy', fingerprint,
                '!ready', now + recovery, '!clock', now, '!scan', '0')
            return {2, recovery}
        end

        if redis.call('HGET', key, '!format') ~= '1' or
            redis.call('HGET', key, '!policy') ~= fingerprint or
            redis.call('PTTL', key) ~= -1 then
            return {2, recovery}
        end

        local ready = tonumber(redis.call('HGET', key, '!ready'))
        local previous = tonumber(redis.call('HGET', key, '!clock'))
        if not ready or not previous then return {2, recovery} end
        if now < previous then return {2, math.max(1, previous - now)} end
        redis.call('HSET', key, '!clock', now)
        if now < ready then return {2, ready - now} end

        local scan = redis.call('HSCAN', key, redis.call('HGET', key, '!scan') or '0', 'COUNT', 16)
        for index = 1, #scan[2], 2 do
            local field = scan[2][index]
            if string.sub(field, 1, 1) ~= '!' then
                local entry = cjson.decode(scan[2][index + 1])
                if tonumber(entry[2]) <= now then redis.call('HDEL', key, field) end
            end
        end
        redis.call('HSET', key, '!scan', scan[1])
        if prepare then return {0, 0} end

        local encoded = redis.call('HGET', key, ARGV[1])
        local count = 0
        local expires = now + window
        if encoded then
            local entry = cjson.decode(encoded)
            if tonumber(entry[2]) > now then
                count = tonumber(entry[1])
                expires = tonumber(entry[2])
            end
        elseif redis.call('HLEN', key) - 5 >= capacity then
            return {2, 1000}
        end

        if count >= limit then return {1, math.max(1, expires - now)} end
        redis.call('HSET', key, ARGV[1], cjson.encode({count + 1, expires}))
        return {0, 0}
        """;
}
