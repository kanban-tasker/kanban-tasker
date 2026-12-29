namespace KanbanTasker.Api.Hosting;

public enum HostingMode
{
    Active,
    Passive
}

public sealed record HostingModeState(HostingMode Mode)
{
    public bool IsActive => Mode == HostingMode.Active;

    public string Name => Mode.ToString().ToLowerInvariant();
}

public static class HostingModeResolver
{
    public const string ConfigurationKey = "Hosting:Mode";

    public static HostingModeState Resolve(IConfiguration configuration, string environmentName)
    {
        var configured = configuration[ConfigurationKey];
        if (string.IsNullOrWhiteSpace(configured))
        {
            if (environmentName.Equals(Environments.Production, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"{ConfigurationKey} must be explicitly configured as Active or Passive in Production.");
            }

            return new HostingModeState(HostingMode.Active);
        }

        var normalized = configured.Trim();
        var mode = normalized.Equals(nameof(HostingMode.Active), StringComparison.OrdinalIgnoreCase)
            ? HostingMode.Active
            : normalized.Equals(nameof(HostingMode.Passive), StringComparison.OrdinalIgnoreCase)
                ? HostingMode.Passive
                : (HostingMode?)null;
        if (mode is null)
        {
            throw new InvalidOperationException(
                $"{ConfigurationKey} must be configured as Active or Passive.");
        }

        return new HostingModeState(mode.Value);
    }
}

public static class HostingDatabaseInitializationPolicy
{
    public static bool ShouldApplyMigrations(HostingModeState state, RuntimeMigrations migrations = RuntimeMigrations.Auto) =>
        state.IsActive && migrations == RuntimeMigrations.Auto;
}
