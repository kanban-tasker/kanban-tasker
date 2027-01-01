using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using KanbanTasker.Api.Billing;
using KanbanTasker.Api.Identity;
using KanbanTasker.Api.RateLimiting;
using KanbanTasker.Api.SharedState;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using KanbanTasker.DataAccess.SharedState;
using Npgsql;

namespace KanbanTasker.Api.Hosting;

/// <summary>Hashes only canonical nonsecret authority settings, never connection strings or credentials.</summary>
public static class RuntimeAdmissionIdentityFactory
{
    public static RuntimeAdmissionIdentity Create(IConfiguration configuration, RuntimeProfile profile, string environment)
    {
        if (profile.SharedState.Provider == SharedStateProvider.Postgres)
            return CreatePostgres(configuration, profile, environment);
        var distributed = profile.SharedState.Provider == SharedStateProvider.Redis;
        var rates = distributed ? Require<RedisRateLimitOptions>(configuration, RedisRateLimitOptions.SectionName, environment) : null;
        var cache = distributed ? Require<RedisBillingCacheOptions>(configuration, RedisBillingCacheOptions.SectionName, environment) : null;
        var legacyTokens = DescribeLegacyTokens(configuration, profile);
        var tokens = IdentityTokenCacheRegistration.RequiresDistributedCache(configuration, profile) && legacyTokens is null
            ? Require<IdentityTokenCacheOptions>(configuration, IdentityTokenCacheOptions.SectionName, environment) : null;
        var deployment = configuration["Runtime:DeploymentId"] ?? rates?.Deployment ?? "single";
        if (!Regex.IsMatch(deployment, "^[A-Za-z0-9_-]{1,64}$", RegexOptions.None, TimeSpan.FromSeconds(1)))
            throw new InvalidOperationException("Runtime:DeploymentId must be a bounded nonsecret deployment name.");
        var policies = new RequestRateLimitPolicies(Options.Create(
            configuration.GetSection("RateLimits").Get<ApiRateLimitOptions>() ?? new()));
        var proxy = configuration.GetSection(ReverseProxyOptions.SectionName).Get<ReverseProxyOptions>() ?? new();
        var descriptor = new ConfigurationDescriptor(
            Version: 1, environment, profile.SharedState.Provider.ToString(),
            Describe(rates, rates?.Deployment), rates?.MaximumCallersPerShard,
            Describe(cache, cache?.Deployment), Describe(tokens, tokens?.Deployment), legacyTokens,
            DescribeKeys(configuration), policies.Rules.OrderBy(rule => rule.Name, StringComparer.Ordinal).ToArray(),
            proxy.Enabled, proxy.Enabled ? proxy.ForwardLimit : 0,
            proxy.Enabled ? proxy.KnownNetworks.Select(CanonicalNetwork).Order(StringComparer.Ordinal).ToArray() : []);
        return new(profile.Runtime.Topology == RuntimeTopology.Multi ? RuntimeAdmissionMode.Multi : RuntimeAdmissionMode.Single,
            deployment, Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(descriptor))));
    }

    private static RuntimeAdmissionIdentity CreatePostgres(IConfiguration configuration, RuntimeProfile profile, string environment)
    {
        var settings = configuration.GetSection(PostgresSharedStateOptions.SectionName).Get<PostgresSharedStateOptions>()
            ?? throw new InvalidOperationException("PostgreSQL shared-state admission settings are required.");
        settings.Validate(environment);
        IdentityTokenCacheRegistration.RequiresDistributedCache(configuration, profile);
        if (!string.IsNullOrWhiteSpace(configuration["Authentication:TokenCache:RedisConnectionString"]))
            throw new InvalidOperationException("PostgreSQL admission cannot use legacy identity storage.");

        var source = configuration.GetConnectionString(configuration["Database:Provider"] ?? "Postgres")
            ?? configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("A PostgreSQL authority is required.");
        var database = new NpgsqlConnectionStringBuilder(source);
        if (string.IsNullOrWhiteSpace(database.Host) || string.IsNullOrWhiteSpace(database.Database))
            throw new InvalidOperationException("PostgreSQL authority requires an explicit host and database.");

        var startupOptions = PostgresStartupOptionsAuthority.ResolveOptions(database.Options,
            Environment.GetEnvironmentVariable("PGOPTIONS"));
        var searchPath = PostgresStartupOptionsAuthority.DescribeSearchPath(database.SearchPath, startupOptions);

        var deployment = configuration["Runtime:DeploymentId"] ?? settings.Deployment;
        if (!Regex.IsMatch(deployment, "^[A-Za-z0-9_-]{1,64}$", RegexOptions.None, TimeSpan.FromSeconds(1)))
            throw new InvalidOperationException("Runtime deployment names must be bounded.");

        var policies = new RequestRateLimitPolicies(Options.Create(configuration.GetSection("RateLimits").Get<ApiRateLimitOptions>() ?? new()));
        var proxy = configuration.GetSection(ReverseProxyOptions.SectionName).Get<ReverseProxyOptions>() ?? new();

        var descriptor = new PostgresConfigurationDescriptor(3, environment, "Postgres",
            database.Host.TrimEnd('.').ToLowerInvariant(), database.Port, database.Database, searchPath.Value,
            "shared_state", settings.Deployment, settings.MaximumCallersPerShard,
            settings.MaximumBillingPayloadBytes, settings.MaximumIdentityPayloadBytes, DescribeKeys(configuration),
            policies.Rules.OrderBy(rule => rule.Name, StringComparer.Ordinal).ToArray(), proxy.Enabled,
            proxy.Enabled ? proxy.ForwardLimit : 0,
            proxy.Enabled ? proxy.KnownNetworks.Select(CanonicalNetwork).Order(StringComparer.Ordinal).ToArray() : [],
            searchPath.IsExplicitlyEmpty,
            settings.EffectiveRateLimitDeployment == settings.Deployment ? null : settings.EffectiveRateLimitDeployment);

        return new(profile.Runtime.Topology == RuntimeTopology.Multi ? RuntimeAdmissionMode.Multi : RuntimeAdmissionMode.Single,
            deployment, Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(descriptor))));
    }

    private static LegacyTokenDescriptor? DescribeLegacyTokens(IConfiguration configuration, RuntimeProfile profile)
    {
        if (!IdentityTokenCacheRegistration.RequiresDistributedCache(configuration, profile)) return null;
        var connection = configuration["Authentication:TokenCache:RedisConnectionString"];
        if (string.IsNullOrWhiteSpace(connection)) return null;
        if (profile.Runtime.Topology != RuntimeTopology.Single
            || configuration.GetSection(IdentityTokenCacheOptions.SectionName).Exists())
            throw new InvalidOperationException("Legacy identity token caching requires Single topology without typed shared token settings.");

        // Parse locally; only this explicit allowlist enters the descriptor. Never serialize the options object.
        var options = ConfigurationOptions.Parse(connection);
        var endpoints = options.EndPoints.Select(endpoint => endpoint switch
        {
            System.Net.DnsEndPoint dns => $"{dns.Host.TrimEnd('.').ToLowerInvariant()}:{dns.Port}",
            System.Net.IPEndPoint ip => $"{ip.Address}:{ip.Port}",
            _ => throw new InvalidOperationException("Unsupported legacy identity cache endpoint.")
        }).Order(StringComparer.Ordinal).ToArray();
        return new(endpoints, options.DefaultDatabase ?? 0, options.Ssl,
            options.ServiceName, configuration["Authentication:TokenCache:RedisInstanceName"] ?? PackageDefaults.DataFolder + ":");
    }

    private static T Require<T>(IConfiguration configuration, string section, string environment) where T : RedisConnectionOptions
    {
        var value = configuration.GetSection(section).Get<T>()
            ?? throw new InvalidOperationException($"Explicit {section} settings are required for runtime admission.");
        value.Validate(environment);
        return value;
    }

    private static StoreDescriptor? Describe(RedisConnectionOptions? value, string? deployment) => value is null ? null :
        new(value.Host.TrimEnd('.').ToLowerInvariant(), value.Port, value.Tls,
            value.Authentication.ToString(), deployment!);

    private static KeyDescriptor DescribeKeys(IConfiguration configuration)
    {
        var keys = configuration.GetSection(DataProtectionKeyOptions.SectionName).Get<DataProtectionKeyOptions>() ?? new();
        keys.Validate(isAppService: false);
        if (keys.UsesAzure)
            return new(keys.ApplicationName, new Uri(keys.AzureBlobUri!).AbsoluteUri, new Uri(keys.AzureKeyIdentifier!).AbsoluteUri);
        if (keys.UseExistingAppServiceKeyRing)
            return new(keys.ApplicationName, AppServiceDataProtection.KeyDirectory, null);
        if (keys.KeyDirectory is not null)
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(keys.KeyDirectory));
            return new(keys.ApplicationName, OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path, null);
        }
        return new(null, "single-host-default", null);
    }

    private static string CanonicalNetwork(string value) => System.Net.IPNetwork.TryParse(value, out var network)
        ? network.ToString() : throw new InvalidOperationException("Runtime admission requires valid trusted proxy networks.");

    private sealed record StoreDescriptor(string Host, int Port, bool Tls, string Authentication, string Namespace);
    private sealed record PostgresConfigurationDescriptor(int Version, string Environment, string SharedProvider,
        string Host, int Port, string Database, string SearchPath, string Schema, string Namespace, int CounterCapacity,
        int MaximumBillingPayloadBytes, int MaximumIdentityPayloadBytes,
        KeyDescriptor Keys, RateLimitRule[] Policies, bool TrustedForwarding, int ForwardLimit, string[] TrustedNetworks,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool EmptySearchPath = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RateLimitNamespace = null);
    private sealed record LegacyTokenDescriptor(string[] Endpoints, int Database, bool Tls, string? Service, string Namespace);
    private sealed record KeyDescriptor(string? Application, string Repository, string? ProtectionKey);
    private sealed record ConfigurationDescriptor(int Version, string Environment, string SharedProvider,
        StoreDescriptor? Security, int? CounterCapacity, StoreDescriptor? BillingCache, StoreDescriptor? IdentityCache,
        LegacyTokenDescriptor? LegacyIdentityCache,
        KeyDescriptor Keys, RateLimitRule[] Policies, bool TrustedForwarding, int ForwardLimit, string[] TrustedNetworks);
}
