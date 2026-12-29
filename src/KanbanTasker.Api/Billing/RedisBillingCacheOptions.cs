using KanbanTasker.Api.SharedState;

namespace KanbanTasker.Api.Billing;

public sealed class RedisBillingCacheOptions : RedisConnectionOptions
{
    public const string SectionName = "SharedState:BillingCache";

    public string Deployment { get; init; } = "";
    public int MaximumFills { get; init; } = 128;
    public int MaximumReaders { get; init; } = 1024;
    public int MaximumPayloadBytes { get; init; } = 262_144;

    public override void Validate(string environment)
    {
        base.Validate(environment);
        if (!IsName(Deployment) || MaximumFills is < 1 or > 1024 || MaximumReaders is < 1 or > 4096
            || MaximumPayloadBytes is < 1 or > 1_048_576)
            throw new InvalidOperationException("Shared Billing cache requires a deployment namespace and bounded capacity.");
    }
}
