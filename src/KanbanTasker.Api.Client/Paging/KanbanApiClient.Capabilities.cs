using System.Security.Cryptography;
using System.Text;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    private readonly SemaphoreSlim _capabilityGate = new(1, 1);
    private readonly TimeProvider _capabilityClock = TimeProvider.System;
    private CapabilityObservation? _capabilityObservation;
    private sealed record CapabilityObservation(string Key, PagingCapabilitiesDto Value, DateTimeOffset ExpiresAt);

    /// <summary>A bounded deployment observation, never account authorization. Unpinned reads are not cached.
    /// An independently owned observation can force a fresh fetch when its owner or lifetime changes.</summary>
    public async Task<PagingCapabilitiesDto?> GetPagingCapabilitiesAsync(CancellationToken cancellationToken = default,
        string? accountAccessToken = null, bool forceRefresh = false)
    {
        await _capabilityGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = CapabilityKey(accountAccessToken);
            var observed = _capabilityObservation;
            if (!forceRefresh && key is not null && observed is not null && observed.Key == key && observed.ExpiresAt > _capabilityClock.GetUtcNow())
                return CloneCapabilities(observed.Value);
            _capabilityObservation = null;
            var value = await FetchPagingCapabilitiesAsync(cancellationToken, accountAccessToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (key is not null && key == CapabilityKey(accountAccessToken) && IsCacheableCapability(value))
                _capabilityObservation = new(key, CloneCapabilities(value!), _capabilityClock.GetUtcNow().AddMinutes(1));
            return IsCacheableCapability(value) ? CloneCapabilities(value!) : value;
        }
        finally { _capabilityGate.Release(); }
    }

    private string? CapabilityKey(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || httpClient.BaseAddress is null) return null;
        // A refreshed/replaced credential cannot reuse another request's observation.
        // Retain only digests, never the credential or parsed token claims.
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))) + ":" +
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(httpClient.BaseAddress.AbsoluteUri)));
    }

    private static bool IsCacheableCapability(PagingCapabilitiesDto? value) =>
        value is { Version: 1, DefaultPageSize: > 0, MaxPageSize: > 0, Collections: not null } &&
        value.DefaultPageSize <= value.MaxPageSize && value.Collections.All(item => !string.IsNullOrWhiteSpace(item));

    private static PagingCapabilitiesDto CloneCapabilities(PagingCapabilitiesDto value) =>
        value with { Collections = value.Collections.ToArray() };
}
