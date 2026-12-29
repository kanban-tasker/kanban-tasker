using KanbanTasker.Api.SharedState;

namespace KanbanTasker.Api.Identity;

public sealed class IdentityTokenCacheOptions : RedisConnectionOptions
{
    public const string SectionName = "SharedState:IdentityTokens";

    public string Deployment { get; init; } = "kanban";

    public int MaximumPayloadBytes { get; init; } = 1_048_576;

    public override void Validate(string environment)
    {
        base.Validate(environment);
        if (!IsName(Deployment) || MaximumPayloadBytes is < 4_096 or > 4_194_304)
            throw new InvalidOperationException("Identity token cache namespace and payload bounds are invalid.");
    }
}
