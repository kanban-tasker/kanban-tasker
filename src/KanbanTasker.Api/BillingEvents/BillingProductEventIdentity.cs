using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.Api.Billing;
using KanbanTasker.DataAccess.Entities;

namespace KanbanTasker.Api.BillingEvents;

internal static class BillingProductEventIdentity
{
    public static BillingProductEventInboxEntity Create(BillingProductEventEnvelope envelope)
    {
        var payload = Encoding.UTF8.GetString(BoundedBillingJson.Serialize(envelope.Payload, 32_000));
        if (payload.Length > 8000) throw new JsonException("Billing event payload exceeds its persisted bound.");
        var inbox = new BillingProductEventInboxEntity
        {
            EventId = envelope.EventId.Trim(), SchemaVersion = envelope.SchemaVersion,
            ProductCode = envelope.ProductCode.Trim(), AccountId = envelope.AccountId.Trim(),
            EventType = envelope.EventType.Trim(), IdempotencyKey = envelope.IdempotencyKey.Trim(),
            OccurredAt = envelope.OccurredAt.ToUniversalTime(), SourceProvider = envelope.Source.Provider.Trim(),
            SourceResourceType = envelope.Source.ResourceType.Trim(), SourceResourceId = envelope.Source.ResourceId.Trim(),
            PayloadJson = payload, Status = "accepted", WorkflowVersion = 1
        };
        inbox.RequestHash = Compute(inbox);
        return inbox;
    }

    public static bool Matches(BillingProductEventInboxEntity stored, BillingProductEventInboxEntity incoming) =>
        string.Equals(stored.RequestHash.Length == 0 ? Compute(stored) : stored.RequestHash,
            incoming.RequestHash, StringComparison.Ordinal);

    public static BillingProductEventEnvelope Restore(BillingProductEventInboxEntity inbox) =>
        new(inbox.EventId, inbox.SchemaVersion, inbox.ProductCode, inbox.AccountId, inbox.EventType,
            inbox.IdempotencyKey, inbox.OccurredAt,
            new BillingProductEventSource(inbox.SourceProvider, inbox.SourceResourceType, inbox.SourceResourceId),
            JsonSerializer.Deserialize<Dictionary<string, object?>>(inbox.PayloadJson,
                new JsonSerializerOptions { MaxDepth = 32 }) ?? throw new JsonException("Billing event payload is missing."));

    private static string Compute(BillingProductEventInboxEntity inbox)
    {
        // PostgreSQL persists microseconds. Normalize equally before acceptance and legacy-row recovery.
        var occurredAt = new DateTimeOffset(inbox.OccurredAt.UtcTicks / 10 * 10, TimeSpan.Zero);
        using var payload = JsonDocument.Parse(inbox.PayloadJson, new JsonDocumentOptions { MaxDepth = 32 });
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(inbox.EventId);
            writer.WriteNumberValue(inbox.SchemaVersion);
            writer.WriteStringValue(inbox.ProductCode);
            writer.WriteStringValue(inbox.AccountId);
            writer.WriteStringValue(inbox.EventType);
            writer.WriteStringValue(inbox.IdempotencyKey);
            writer.WriteStringValue(occurredAt.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteStringValue(inbox.SourceProvider);
            writer.WriteStringValue(inbox.SourceResourceType);
            writer.WriteStringValue(inbox.SourceResourceId);
            WriteCanonical(writer, payload.RootElement);
            writer.WriteEndArray();
        }
        return Convert.ToHexStringLower(SHA256.HashData(stream.GetBuffer().AsSpan(0, checked((int)stream.Length))));
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            string? previous = null;
            foreach (var property in element.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal))
            {
                if (property.Name == previous) throw new JsonException("Duplicate Billing payload property.");
                writer.WritePropertyName(property.Name);
                WriteCanonical(writer, property.Value);
                previous = property.Name;
            }
            writer.WriteEndObject();
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var child in element.EnumerateArray()) WriteCanonical(writer, child);
            writer.WriteEndArray();
        }
        else
        {
            element.WriteTo(writer);
        }
    }
}
