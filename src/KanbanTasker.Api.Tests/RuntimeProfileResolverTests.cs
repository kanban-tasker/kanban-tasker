using KanbanTasker.Api.Hosting;
using Microsoft.Extensions.Configuration;

namespace KanbanTasker.Api.Tests;

public sealed class RuntimeProfileResolverTests
{
    [Fact]
    public void SinglePostgresDatabaseWithMemoryStateAllowsAutomaticMigrations()
    {
        using var config = Profile("Single", "Memory");
        config["Runtime:Migrations"] = "Auto";

        var profile = RuntimeProfileResolver.Resolve(config);

        Assert.Equal(RuntimeMigrations.Auto, profile.Runtime.Migrations);
        Assert.Equal(SharedStateProvider.Memory, profile.SharedState.Provider);
    }

    [Theory]
    [InlineData("Single", "Postgres")]
    [InlineData("Multi", "Postgres")]
    [InlineData("Multi", "Redis")]
    public void ReplicasOrPostgresSharedStateRequireExplicitMigrations(string topology, string provider)
    {
        using var config = Profile(topology, provider);
        Assert.Equal(RuntimeMigrations.Explicit, RuntimeProfileResolver.Resolve(config).Runtime.Migrations);

        config["Runtime:Migrations"] = "Auto";
        Assert.Throws<InvalidOperationException>(() => RuntimeProfileResolver.Resolve(config));
    }

    [Theory]
    [InlineData("Redis", "Database:Provider", "Sqlite")]
    [InlineData("Redis", "SharedState:Provider", "Memory")]
    [InlineData("Redis", "Authentication:TokenCache:Provider", "Memory")]
    [InlineData("Postgres", "Authentication:TokenCache:Provider", "Redis")]
    public void RejectsIncompatibleReplicaSettings(string provider, string setting, string value)
    {
        using var config = Profile("Multi", provider);
        Assert.Equal(RuntimeTopology.Multi, RuntimeProfileResolver.Resolve(config).Runtime.Topology);

        config[setting] = value;
        Assert.Throws<InvalidOperationException>(() => RuntimeProfileResolver.Resolve(config));
    }

    [Fact]
    public void ExplicitMigrationsRejectEnsureCreated()
    {
        using var config = Profile("Single", "Memory");
        config["Database:EnsureCreated"] = "true";

        Assert.Throws<InvalidOperationException>(() => RuntimeProfileResolver.Resolve(config));
    }

    private static ConfigurationManager Profile(string topology, string provider) => new()
    {
        ["Runtime:Topology"] = topology,
        ["Runtime:Migrations"] = "Explicit",
        ["Database:Provider"] = "Postgres",
        ["SharedState:Provider"] = provider,
        ["Authentication:TokenCache:Provider"] = provider,
        ["DataProtection:KeyDirectory"] = Path.Combine(Path.GetTempPath(), "kanban-test-keys"),
        ["DataProtection:ApplicationName"] = "RuntimeProfileTests"
    };
}
