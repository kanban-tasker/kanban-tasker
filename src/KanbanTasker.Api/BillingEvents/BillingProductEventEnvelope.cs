using System.Text.Json.Serialization;

namespace KanbanTasker.Api.BillingEvents;

public sealed record BillingProductEventEnvelope(
    string EventId,
    int SchemaVersion,
    string ProductCode,
    string AccountId,
    string EventType,
    string IdempotencyKey,
    DateTimeOffset OccurredAt,
    BillingProductEventSource Source,
    Dictionary<string, object?> Payload);

public sealed record BillingProductEventSource(
    string Provider,
    string ResourceType,
    string ResourceId);

public sealed record BillingProductEventResponse(
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message = null);
