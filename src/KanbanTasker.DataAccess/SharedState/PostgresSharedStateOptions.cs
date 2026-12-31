using System.Text.RegularExpressions;

namespace KanbanTasker.DataAccess.SharedState;

public sealed class PostgresSharedStateOptions
{
    public const string SectionName = "SharedState:Postgres";

    public string Deployment { get; init; } = "";
    public string? RateLimitDeployment { get; init; }
    public string EffectiveRateLimitDeployment => RateLimitDeployment ?? Deployment;
    public int MaximumConnections { get; init; } = 4;
    public int MinimumConnections { get; init; }
    public int MaximumPendingCommands { get; init; } = 128;
    public int MaximumCallersPerShard { get; init; } = 2_048;
    public int MaximumFills { get; init; } = 128;
    public int MaximumReaders { get; init; } = 1_024;
    public int MaximumBillingPayloadBytes { get; init; } = 262_144;
    public int MaximumIdentityPayloadBytes { get; init; } = 1_048_576;

    public void Validate(string environment)
    {
        RequireName(environment);
        RequireName(Deployment);
        RequireName(EffectiveRateLimitDeployment);
        RequireRange(MaximumConnections, 1, 32);
        RequireRange(MinimumConnections, 0, MaximumConnections);
        RequireRange(MaximumPendingCommands, 1, 1_024);
        RequireRange(MaximumCallersPerShard, 1, 16_384);
        RequireRange(MaximumFills, 1, 1_024);
        RequireRange(MaximumReaders, 1, 4_096);
        RequireRange(MaximumBillingPayloadBytes, 1, 1_048_576);
        RequireRange(MaximumIdentityPayloadBytes, 4_096, 4_194_304);
    }

    private static void RequireName(string value)
    {
        if (!Regex.IsMatch(value, "^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            throw new InvalidOperationException("PostgreSQL shared state requires bounded environment and deployment names.");
    }

    private static void RequireRange(int value, int minimum, int maximum)
    {
        if (value < minimum || value > maximum)
            throw new InvalidOperationException("PostgreSQL shared-state capacity is outside its supported bound.");
    }
}
