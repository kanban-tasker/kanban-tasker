using System.Text.Json;
using System.Text.Json.Serialization;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Mcp.Contracts;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace KanbanTasker.Api.Mcp.Transport;

/// <summary>A positive classifier only. All other wire shapes remain owned by the SDK.</summary>
internal sealed record McpWriteScopeRequest(string Scope, int WorkspaceId)
{
    private const string ModernProtocol = "2026-07-28";
    private const string VersionMeta = "io.modelcontextprotocol/protocolVersion";
    private const string CapabilitiesMeta = "io.modelcontextprotocol/clientCapabilities";
    private static readonly string[] LegacyProtocols = ["2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25"];
    private static readonly JsonSerializerOptions ArgumentsJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true, MaxDepth = 16
    };

    internal static async Task<McpWriteScopeRequest?> ReadAsync(HttpRequest request, bool compatibility, CancellationToken token)
    {
        var body = request.Body;
        if (!body.CanSeek || body.Position != 0 || body.Length > McpTransportRequestMiddleware.MaximumRequestBytes ||
            !request.HasJsonContentType() || !AcceptsTransport(request)) return null;
        var position = body.Position;
        try
        {
            using var document = await JsonDocument.ParseAsync(body, new() { MaxDepth = 16 }, token);
            return Classify(document.RootElement, request, compatibility);
        }
        catch (JsonException) { return null; }
        finally { body.Position = position; }
    }

    private static McpWriteScopeRequest? Classify(JsonElement root, HttpRequest request, bool compatibility)
    {
        if (!IsCall(root)) return null;
        if (!root.TryGetProperty("params", out var parameters) ||
            !Fields(parameters, ["name", "arguments", "_meta"]) ||
            !parameters.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String) return null;
        var tool = name.GetString()!;
        if (!parameters.TryGetProperty("arguments", out var arguments) || !Fields(arguments, ["request"]) ||
            !arguments.TryGetProperty("request", out var input) || !Unique(input) ||
            !ProtocolMatches(request, parameters, tool, compatibility)) return null;
        return ReadArguments(tool, input);
    }

    private static bool IsCall(JsonElement root) => Fields(root, ["jsonrpc", "id", "method", "params"]) &&
        String(root, "jsonrpc", "2.0") && String(root, "method", "tools/call") && HasRequestId(root);

    private static McpWriteScopeRequest? ReadArguments(string tool, JsonElement input)
    {
        // Bind the existing DTOs without invoking domain workflows or inventing a second schema.
        return tool switch
        {
            "create_task" => From(input.Deserialize<CreateTaskRequest>(ArgumentsJson)?.WorkspaceId, DelegatedScopes.CreateTask),
            "update_task" => From(input.Deserialize<UpdateTaskRequest>(ArgumentsJson)?.WorkspaceId, DelegatedScopes.UpdateTask),
            "complete_task" => From(input.Deserialize<CompleteTaskRequest>(ArgumentsJson)?.WorkspaceId, DelegatedScopes.UpdateTask),
            "move_task" => From(input.Deserialize<MoveTaskRequest>(ArgumentsJson)?.WorkspaceId, DelegatedScopes.MoveTask),
            _ => null
        };
    }

    private static McpWriteScopeRequest? From(int? workspaceId, string scope) =>
        workspaceId is > 0 ? new(scope, workspaceId.Value) : null;

    private static bool ProtocolMatches(HttpRequest request, JsonElement parameters, string tool, bool compatibility)
    {
        var versions = request.Headers["MCP-Protocol-Version"];
        if (versions.Count > 1 || request.Headers.ContainsKey("Mcp-Session-Id") ||
            request.Headers.Keys.Any(name => name.StartsWith("Mcp-Param-", StringComparison.OrdinalIgnoreCase))) return false;
        var version = versions.Count == 1 ? versions[0] : null;
        if (version != ModernProtocol && !(compatibility && (version is null || LegacyProtocols.Contains(version)))) return false;
        if (!HeaderMatches(request, "Mcp-Method", "tools/call", version == ModernProtocol) ||
            !HeaderMatches(request, "Mcp-Name", tool, version == ModernProtocol)) return false;
        return MetadataMatches(parameters, version);
    }

    private static bool MetadataMatches(JsonElement parameters, string? version)
    {
        if (!parameters.TryGetProperty("_meta", out var metadata)) return version != ModernProtocol;
        if (!Unique(metadata)) return false;
        if (metadata.TryGetProperty(VersionMeta, out var declared) &&
            (declared.ValueKind != JsonValueKind.String || declared.GetString() != version)) return false;
        if (!TypedMetadata(metadata)) return false;
        if (version != ModernProtocol) return true;
        return String(metadata, VersionMeta, ModernProtocol) &&
            metadata.TryGetProperty(CapabilitiesMeta, out var capabilities) && capabilities.ValueKind == JsonValueKind.Object;
    }

    private static bool TypedMetadata(JsonElement metadata)
    {
        if (metadata.TryGetProperty(CapabilitiesMeta, out var capabilities))
            _ = capabilities.Deserialize<ClientCapabilities>(McpJsonUtilities.DefaultOptions);
        if (metadata.TryGetProperty("io.modelcontextprotocol/clientInfo", out var client))
            _ = client.Deserialize<Implementation>(McpJsonUtilities.DefaultOptions);
        return true;
    }

    private static bool HeaderMatches(HttpRequest request, string header, string expected, bool required)
    {
        var values = request.Headers[header];
        if (values.Count == 0) return !required;
        if (values.Count != 1) return false;
        var value = values[0]?.Trim() ?? "";
        return (header == "Mcp-Name" ? McpHeaderEncoder.DecodeValue(value) : value) == expected;
    }

    private static bool AcceptsTransport(HttpRequest request)
    {
        try
        {
            var accept = request.GetTypedHeaders().Accept;
            return accept.Any(value => value.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)) &&
                accept.Any(value => value.MediaType.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase));
        }
        catch (FormatException) { return false; }
    }

    private static bool HasRequestId(JsonElement root) => root.TryGetProperty("id", out var id) &&
        (id.ValueKind == JsonValueKind.String || (id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out _)));

    private static bool String(JsonElement value, string property, string expected) =>
        value.TryGetProperty(property, out var field) && field.ValueKind == JsonValueKind.String && field.GetString() == expected;

    private static bool Fields(JsonElement value, string[] allowed) => Unique(value) &&
        value.EnumerateObject().All(property => allowed.Contains(property.Name, StringComparer.Ordinal));

    private static bool Unique(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return value.EnumerateObject().All(property => names.Add(property.Name)) &&
            value.EnumerateObject().All(property => property.Value.ValueKind != JsonValueKind.Object || Unique(property.Value));
    }
}
