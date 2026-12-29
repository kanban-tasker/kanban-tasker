using Microsoft.Extensions.Caching.Memory;

namespace KanbanTasker.Api.Billing;

public sealed partial class RemoteBillingGateway
{
    // One process-local service identity per cache. Never store a token in the
    // cross-worker account cache or let a maintenance read extend user access.
    private sealed class BillingServiceTokens(IMemoryCache memory, TimeProvider clock)
    {
        private const string Key = "billing-service-token";
        private readonly object gate = new();
        private readonly SemaphoreSlim diagnostics = new(1, 1);
        private Lazy<Task<string>>? flight;
        private long? lastDemand;
        private (long Started, TimeSpan Delay)? refreshBackoff;
        private long issued;
        private TimeSpan lifetime;
        private long revision;

        public Task<string> GetAsync(Func<bool, CancellationToken, Task<TokenResponse>> request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Lazy<Task<string>> pending;
            lock (gate)
            {
                lastDemand = clock.GetTimestamp();
                if (Current() is { } token) return Task.FromResult(token);
                pending = flight ??= CreateFlight(request, CancellationToken.None);
            }
            return pending.Value.WaitAsync(ct);
        }

        public async Task RefreshIfDueAsync(Func<bool, CancellationToken, Task<TokenResponse>> request,
            Func<IDisposable?> tryEnter, CancellationToken ct)
        {
            Lazy<Task<string>> pending;
            IDisposable? permit;
            lock (gate)
            {
                // Timer ticks are fixed. Retry-After starts when the failure arrives.
                if (refreshBackoff is { } pause && clock.GetElapsedTime(pause.Started) < pause.Delay) return;
                // Health probes alone must never keep an idle worker refreshing.
                if (flight is not null || lastDemand is not { } last || clock.GetElapsedTime(last) >= TimeSpan.FromMinutes(30)
                    || lifetime < TimeSpan.FromMinutes(4) || clock.GetElapsedTime(issued) < lifetime - TimeSpan.FromMinutes(2)
                    || Current() is null) return;
                permit = tryEnter();
                if (permit is null) return;
                pending = flight = CreateFlight(request, ct, refresh: true);
            }
            using (permit) await pending.Value;
        }

        private Lazy<Task<string>> CreateFlight(Func<bool, CancellationToken, Task<TokenResponse>> request,
            CancellationToken ct, bool refresh = false) =>
            new(async () =>
            {
                try { return await AcquireAsync(request, false, ct); }
                catch (BillingGatewayException error) when (refresh && error.RetryAfter is { } delay && delay > TimeSpan.Zero)
                {
                    lock (gate) refreshBackoff = (clock.GetTimestamp(), delay);
                    throw;
                }
                finally { lock (gate) flight = null; }
            });

        public async Task<string> GetDiagnosticAsync(Func<bool, CancellationToken, Task<TokenResponse>> request, CancellationToken ct)
        {
            lock (gate) if (Current() is { } token) return token;
            await diagnostics.WaitAsync(ct);
            try
            {
                lock (gate) if (Current() is { } cached) return cached;
                return await AcquireAsync(request, true, ct);
            }
            finally { diagnostics.Release(); }
        }

        private string? Current()
        {
            if (revision != 0 && clock.GetElapsedTime(issued) >= lifetime) return null;
            return memory.TryGetValue<string>(Key, out var token) && !string.IsNullOrWhiteSpace(token) ? token : null;
        }

        private async Task<string> AcquireAsync(Func<bool, CancellationToken, Task<TokenResponse>> request,
            bool diagnostic, CancellationToken ct)
        {
            long observed;
            lock (gate) observed = revision;
            var start = clock.GetTimestamp();
            var response = await request(diagnostic, ct);
            ct.ThrowIfCancellationRequested();
            // Measure from request start and keep the original twelve-minute ceiling.
            var seconds = response.ExpiresIn ?? 900;
            var ttl = TimeSpan.FromSeconds(Math.Min(720, seconds - Math.Min(30, seconds / 10)));
            lock (gate)
            {
                if (revision != observed && Current() is { } winner) return winner;
                var remaining = ttl - clock.GetElapsedTime(start);
                if (string.IsNullOrWhiteSpace(response.AccessToken) || remaining <= TimeSpan.Zero)
                    throw new HttpRequestException("Billing returned an unusable service credential.");
                memory.Set(Key, response.AccessToken, remaining);
                issued = start;
                lifetime = ttl;
                revision++;
                return response.AccessToken;
            }
        }
    }
}
