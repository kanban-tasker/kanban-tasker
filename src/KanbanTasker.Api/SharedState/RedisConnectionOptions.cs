using System.Text.RegularExpressions;

namespace KanbanTasker.Api.SharedState;

public enum RedisAuthentication
{
    Local,
    ManagedIdentity
}

/// <summary>Bounded transport settings for separate Redis infrastructure stores.</summary>
public class RedisConnectionOptions
{
    public string Host { get; init; } = "localhost";
    public int Port { get; init; } = 6379;
    public bool Tls { get; init; }
    public RedisAuthentication Authentication { get; init; } = RedisAuthentication.Local;
    public string? ManagedIdentityClientId { get; init; }
    public bool AllowUnauthenticatedDevelopment { get; init; }
    public int ConnectTimeoutMilliseconds { get; init; } = 5_000;
    public int CommandTimeoutMilliseconds { get; init; } = 1_000;
    public int MaximumPendingCommands { get; init; } = 128;

    public virtual void Validate(string environment)
    {
        if (!IsName(environment) || string.IsNullOrWhiteSpace(Host)
            || Uri.CheckHostName(Host) == UriHostNameType.Unknown || Port is < 1 or > 65_535)
            throw new InvalidOperationException("Redis requires a valid host, port and environment namespace.");

        if (ConnectTimeoutMilliseconds is < 100 or > 30_000 || CommandTimeoutMilliseconds is < 100 or > 5_000
            || MaximumPendingCommands is < 1 or > 1_024)
            throw new InvalidOperationException("Redis deadlines and pending commands must be bounded.");

        if (Authentication == RedisAuthentication.ManagedIdentity)
        {
            if (!Tls || AllowUnauthenticatedDevelopment
                || (ManagedIdentityClientId is not null && !Guid.TryParse(ManagedIdentityClientId, out _)))
                throw new InvalidOperationException("Managed Redis requires TLS and a valid managed identity without local fallback.");
            return;
        }

        if (Authentication != RedisAuthentication.Local || !AllowUnauthenticatedDevelopment
            || ManagedIdentityClientId is not null || environment is not ("Development" or "Testing"))
            throw new InvalidOperationException("Unauthenticated Redis requires explicit Development/Testing configuration.");
    }

    protected static bool IsName(string value) =>
        Regex.IsMatch(value, "^[a-zA-Z0-9_-]{1,64}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}
