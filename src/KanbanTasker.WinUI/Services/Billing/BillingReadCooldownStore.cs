using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.Configuration;

namespace KanbanTasker.WinUI.Services.Billing;

// Retry timing only. Persisted values never grant access or replace a fresh server read.
public sealed class BillingReadCooldownStore(
    IConfiguration configuration,
    ISettingsService? settings = null,
    ILoggerService? logger = null,
    TimeProvider? clock = null)
{
    private readonly object _sync = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly string _backend = BackendAddressResolver.Resolve(
        configuration["Backend:BaseUrl"],
        configuration.GetValue("Backend:UseHttpsForLocalApi", false)).TrimEnd('/');

    public DateTimeOffset Read(int? accountId)
    {
        lock (_sync)
        {
            if (accountId is null || settings is null) return default;

            try
            {
                var saved = settings.Get<Cooldown?>(Key(accountId.Value), null);
                var now = _clock.GetUtcNow();
                if (saved is not null && saved.RecordedAt <= now && saved.RetryAt > now
                    && saved.RetryAt - saved.RecordedAt <= TimeSpan.FromDays(1))
                {
                    return saved.RetryAt;
                }

                if (saved is not null) Clear(accountId);
            }
            catch (Exception)
            {
                logger?.Warn("Billing read cooldown storage is unavailable.");
            }

            return default;
        }
    }

    public void Save(int? accountId, DateTimeOffset retryAt)
    {
        lock (_sync)
        {
            if (accountId is null || settings is null) return;

            try
            {
                var now = _clock.GetUtcNow();
                if (retryAt <= now || retryAt - now > TimeSpan.FromDays(1)) return;
                var existing = Read(accountId);
                settings.Set(Key(accountId.Value), new Cooldown(now, existing > retryAt ? existing : retryAt));
            }
            catch (Exception)
            {
                logger?.Warn("Billing read cooldown could not be saved.");
            }
        }
    }

    public void Clear(int? accountId)
    {
        lock (_sync)
        {
            if (accountId is null || settings is null) return;

            try
            {
                settings.Set<Cooldown?>(Key(accountId.Value), null);
            }
            catch (Exception)
            {
                logger?.Warn("Billing read cooldown could not be cleared.");
            }
        }
    }

    private string Key(int accountId)
    {
        var scope = _backend + "|" + accountId.ToString(CultureInfo.InvariantCulture);
        return "CloudWorkspace.BillingReadCooldown." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
    }

    public sealed record Cooldown(DateTimeOffset RecordedAt, DateTimeOffset RetryAt);
}
