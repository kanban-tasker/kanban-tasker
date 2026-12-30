using System.Text.Json;
using KanbanTasker.Application.Billing;

namespace KanbanTasker.Api.Billing;

// Apply the local operator's policy after reading the catalog or entitlement cache.
// Never alter the shared snapshot or turn malformed paid allowances into unlimited access.
internal sealed record IndependentAttachmentPolicy(bool Enabled, long? AccountCeilingBytes)
{
    private const string Access = "attachments.enabled";
    private const string Storage = "attachments.storage_bytes";

    public BillingPlan Apply(BillingPlan plan)
    {
        if (!plan.EffectiveFeatures.ContainsKey(Access) && !plan.EffectiveFeatures.ContainsKey(Storage)
            && plan.Entitlements?.ContainsKey(Access) != true && plan.Entitlements?.ContainsKey(Storage) != true)
            return plan;
        return plan with
        {
            Features = Apply(plan.EffectiveFeatures),
            Entitlements = plan.Entitlements is null ? null : Apply(plan.Entitlements)
        };
    }

    public BillingEntitlements Apply(BillingEntitlements access) =>
        access with { Features = Apply(access.Features) };

    private IReadOnlyDictionary<string, object?> Apply(IReadOnlyDictionary<string, object?> features)
    {
        var allowed = Enabled && features.TryGetValue(Access, out var access)
            && access is true or JsonElement { ValueKind: JsonValueKind.True };
        var bytes = features.GetValueOrDefault(Storage) switch
        {
            int value => value,
            long value => value,
            JsonElement { ValueKind: JsonValueKind.Number } element when element.TryGetInt64(out var value) => value,
            _ => 0L
        };
        var capacity = allowed ? Math.Min(bytes, AccountCeilingBytes ?? long.MaxValue) : 0L;
        return new Dictionary<string, object?>(features, StringComparer.Ordinal)
        {
            [Access] = capacity > 0,
            [Storage] = Math.Max(0L, capacity)
        };
    }
}
