using System.Text.Json;

namespace KanbanTasker.Application.Notifications;

public enum ApnsEnvironment
{
    Sandbox,
    Production
}

public static class ApnsEnvironmentMetadata
{
    public static ApnsEnvironment? Read(string? metadataJson)
    {
        if (string.IsNullOrWhiteSpace(metadataJson)) return null;

        try
        {
            using var document = JsonDocument.Parse(metadataJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name.Trim(), "environment", StringComparison.OrdinalIgnoreCase))
                {
                    return property.Value.ValueKind == JsonValueKind.String
                        ? Normalize(property.Value.GetString())
                        : null;
                }
            }
        }
        catch (JsonException)
        {
            // Older registrations may have invalid metadata; retain the configured fallback.
        }

        return null;
    }

    private static ApnsEnvironment? Normalize(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "sandbox" or "development" => ApnsEnvironment.Sandbox,
        "production" => ApnsEnvironment.Production,
        _ => null
    };
}
