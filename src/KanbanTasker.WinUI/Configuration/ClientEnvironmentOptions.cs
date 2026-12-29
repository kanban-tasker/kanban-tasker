using KanbanTasker.Api.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using System;
using System.Data.Common;
using System.IO;

namespace KanbanTasker.WinUI.Configuration;

public sealed class ClientEnvironmentOptions
{
    public const string SectionName = "ClientEnvironment";

    public string Name { get; init; } = Environments.Production;
    public string SettingsNamespace { get; init; } = string.Empty;
    public string ProtocolScheme { get; init; } = "kanban-community";
    public string DataRoot { get; init; } = "%LOCALAPPDATA%\\KanbanTaskerCommunity";
    public string WebBaseUrl { get; init; } = "https://cloud.example.invalid";
    public string DisplayName { get; init; } = "Kanban Tasker";
    public bool ShowEnvironmentBadge { get; init; }

    public string ExpandedDataRoot => Path.GetFullPath(Environment.ExpandEnvironmentVariables(DataRoot));
    public string TasksRoot => Path.Combine(ExpandedDataRoot, "Tasks");
    public string CloudMigrationBackupsRoot => Path.Combine(ExpandedDataRoot, "CloudMigrationBackups");
    public string CloudOffboardingBackupsRoot => Path.Combine(ExpandedDataRoot, "CloudOffboardingBackups");
    private string ProviderScope { get; init; } = string.Empty;
    public string SettingsPrefix => string.IsNullOrWhiteSpace(SettingsNamespace)
        ? string.Empty
        : $"{SettingsNamespace.Trim()}::{ProviderScope}";

    public string BuildProtocolUrl(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return $"{ProtocolScheme}://{path.TrimStart('/')}";
    }

    public static ClientEnvironmentOptions CreateAndValidate(
        IConfiguration configuration,
        string hostEnvironmentName,
        bool localAcceptancePackage = false)
    {
        var section = configuration.GetSection(SectionName);
        var options = new ClientEnvironmentOptions
        {
            ProviderScope = GetProviderScope(configuration),
            Name = section["Name"] ?? hostEnvironmentName,
            SettingsNamespace = section["SettingsNamespace"] ?? string.Empty,
            ProtocolScheme = section["ProtocolScheme"] ?? "kanban-community",
            DataRoot = section["DataRoot"] ?? "%LOCALAPPDATA%\\KanbanTaskerCommunity",
            WebBaseUrl = section["WebBaseUrl"] ?? "https://cloud.example.invalid",
            DisplayName = section["DisplayName"] ?? "Kanban Tasker",
            ShowEnvironmentBadge = section.GetValue("ShowEnvironmentBadge", false)
        };

        options.Validate(configuration, hostEnvironmentName, localAcceptancePackage);
        Directory.CreateDirectory(options.ExpandedDataRoot);
        return options;
    }

    // Preserve existing local and OIDC settings. Never restore a remembered
    // provider account or migration choice from a different API origin.
    private static string GetProviderScope(IConfiguration config)
    {
        var mode = config["Authentication:Mode"] ?? "Oidc";
        var microsoft = config.GetValue<bool>("Authentication:Microsoft:Enabled");
        var google = config.GetValue<bool>("Authentication:Google:Enabled");
        var apple = config.GetValue<bool>("Authentication:AppleSignIn:Enabled");
        if (mode.Equals("Oidc", StringComparison.OrdinalIgnoreCase) && !microsoft && !google && !apple)
            return string.Empty;
        if (!mode.Equals("Providers", StringComparison.OrdinalIgnoreCase) || !(microsoft || google || apple))
            throw new InvalidOperationException("Select Oidc or enable one or more Providers.");
        if (microsoft && (!Guid.TryParse(config["Graph:ClientId"], out var clientId) || clientId == Guid.Empty ||
            !(config["Backend:Scopes:0"]?.EndsWith("/access_as_user", StringComparison.Ordinal) ?? false)))
            throw new InvalidOperationException("Microsoft sign-in needs a desktop client ID and a delegated API scope.");
        var server = System.Text.Encoding.UTF8.GetBytes(config["Backend:BaseUrl"] ?? "");
        return "Providers:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(server)) + "::";
    }

    private void Validate(IConfiguration configuration, string hostEnvironmentName, bool localAcceptancePackage)
    {
        var expectedRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KanbanTaskerCommunity");
        if (!Name.Equals(hostEnvironmentName, StringComparison.OrdinalIgnoreCase) ||
            ProtocolScheme != "kanban-community" || SettingsNamespace != "Community" ||
            !ExpandedDataRoot.Equals(expectedRoot, StringComparison.OrdinalIgnoreCase) ||
            configuration["DatabaseType"] != "SQLite" ||
            configuration.GetValue<bool>("Notifications:CloudPush:Windows:Enabled") ||
            localAcceptancePackage)
            throw new InvalidOperationException("Community requires its own protocol, settings and local database.");
        ValidateSqliteDataSource(configuration, expectedRoot, "The Community database must be under its own data root.");
        foreach (var url in new[] { WebBaseUrl, configuration["Backend:BaseUrl"] })
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var origin) || origin.UserInfo.Length > 0 ||
                (origin.Scheme != Uri.UriSchemeHttps && !(origin.Scheme == Uri.UriSchemeHttp && origin.IsLoopback)) ||
                origin.GetLeftPart(UriPartial.Authority) != url)
                throw new InvalidOperationException("Use a dedicated HTTPS origin or loopback development address.");
        }
    }

    private static void ValidateSqliteDataSource(
        IConfiguration configuration,
        string expandedDataRoot,
        string errorMessage)
    {
        try
        {
            var connectionString = Environment.ExpandEnvironmentVariables(
                configuration.GetConnectionString("SQLite") ?? string.Empty);
            var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
            var hasDataSource = TryGetNonEmptyString(builder, "Data Source", out var dataSource);
            var hasDataSourceAlias = TryGetNonEmptyString(builder, "DataSource", out var dataSourceAlias);
            if (!hasDataSource && !hasDataSourceAlias)
            {
                throw new InvalidOperationException(errorMessage);
            }

            var normalizedDataSource = hasDataSource ? Path.GetFullPath(dataSource) : null;
            var normalizedDataSourceAlias = hasDataSourceAlias ? Path.GetFullPath(dataSourceAlias) : null;
            if (hasDataSource &&
                hasDataSourceAlias &&
                !normalizedDataSource!.Equals(normalizedDataSourceAlias, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(errorMessage);
            }

            var expectedDataSource = Path.GetFullPath(Path.Combine(expandedDataRoot, "kanban-tasker.db"));
            var actualDataSource = normalizedDataSource ?? normalizedDataSourceAlias!;

            if (!actualDataSource.Equals(expectedDataSource, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(errorMessage);
            }
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            throw new InvalidOperationException(errorMessage, exception);
        }
    }

    private static bool TryGetNonEmptyString(
        DbConnectionStringBuilder builder,
        string key,
        out string value)
    {
        if (builder.TryGetValue(key, out var configuredValue) &&
            configuredValue is string configuredString &&
            !string.IsNullOrWhiteSpace(configuredString))
        {
            value = configuredString;
            return true;
        }

        value = string.Empty;
        return false;
    }
}
