using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace KanbanTasker.Api.Mcp.Clients;

public enum McpMetadataVerification { Invalid, Verified, TemporarilyUnavailable }

/// <summary>
/// Fetches only an explicitly approved, hash-pinned public client document. No
/// dynamic registration, cookies, credentials, redirects, logos or token passthrough.
/// </summary>
public sealed class McpClientMetadataVerifier : IDisposable
{
    public const string HashProperty = "kanban_mcp_client_metadata_sha256";
    private readonly HttpClient client;
    private readonly HashSet<string> activePublishers = new(StringComparer.OrdinalIgnoreCase);

    public McpClientMetadataVerifier() : this(McpMetadataNetwork.CreateClient()) { }

    internal McpClientMetadataVerifier(HttpClient client) => this.client = client;

    public async Task<McpMetadataVerification> VerifyAsync(ReviewedMcpClient registration, string expectedHash, CancellationToken cancellationToken)
    {
        if (!IsMetadataUrl(registration.ClientId) || expectedHash.Length != 64 ||
            expectedHash.Any(character => !char.IsAsciiHexDigit(character)))
        {
            return McpMetadataVerification.Invalid;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var publisher = new Uri(registration.ClientId).IdnHost;
        lock (activePublishers)
        {
            // Reserve room for a second publisher and never queue unattended sign-ins.
            if (activePublishers.Count >= 2 || !activePublishers.Add(publisher))
                return McpMetadataVerification.TemporarilyUnavailable;
        }

        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            using var request = new HttpRequestMessage(HttpMethod.Get, registration.ClientId)
            {
                Version = HttpVersion.Version11,
                VersionPolicy = HttpVersionPolicy.RequestVersionExact
            };
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout || (int)response.StatusCode >= 500)
                return McpMetadataVerification.TemporarilyUnavailable;

            if (response.StatusCode != HttpStatusCode.OK ||
                response.Content.Headers.ContentType?.MediaType != "application/json" ||
                response.Content.Headers.ContentEncoding.Count != 0 || response.Content.Headers.ContentLength > 16384)
            {
                return McpMetadataVerification.Invalid;
            }

            await using var body = await response.Content.ReadAsStreamAsync(deadline.Token);
            var content = new byte[16385];
            var length = 0;
            while (length < content.Length)
            {
                var read = await body.ReadAsync(content.AsMemory(length), deadline.Token);
                if (read == 0)
                {
                    break;
                }

                length += read;
            }

            return length <= 16384 && VerifyDocument(content.AsMemory(0, length), expectedHash, registration)
                ? McpMetadataVerification.Verified : McpMetadataVerification.Invalid;
        }
        catch (JsonException)
        {
            return McpMetadataVerification.Invalid;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException ||
            exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return McpMetadataVerification.TemporarilyUnavailable;
        }
        finally
        {
            lock (activePublishers) activePublishers.Remove(publisher);
        }
    }

    public static bool IsMetadataUrl(string value)
    {
        return value.Length is > 0 and <= 400 && !value.Any(char.IsControl) &&
            Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
            uri.AbsoluteUri == value && uri.Port == 443 && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
            uri.Query.Length == 0 && uri.AbsolutePath != "/" && Uri.CheckHostName(uri.Host) == UriHostNameType.Dns &&
            !uri.IsLoopback && !uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool VerifyDocument(ReadOnlyMemory<byte> content, string expectedHash, ReviewedMcpClient registration)
    {
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(content.Span)), expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        using var document = JsonDocument.Parse(content, new() { MaxDepth = 8 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            root.EnumerateObject().GroupBy(item => item.Name, StringComparer.Ordinal).Any(group => group.Count() != 1) ||
            !Matches(root, "client_id", registration.ClientId) || !Matches(root, "client_name", registration.DisplayName) ||
            !SupportsReviewedPublicClient(root) ||
            (root.TryGetProperty("application_type", out var applicationType) &&
                (applicationType.ValueKind != JsonValueKind.String ||
                 applicationType.GetString() != (registration.NativeLoopback ? "native" : "web"))) ||
            !root.TryGetProperty("redirect_uris", out var redirects) || redirects.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var callbacks = redirects.EnumerateArray().ToArray();
        if (callbacks.Length != registration.RedirectUris.Length || callbacks.Any(item => item.ValueKind != JsonValueKind.String) ||
            !callbacks.Select(item => item.GetString()).Order(StringComparer.Ordinal)
                .SequenceEqual(registration.RedirectUris.Order(StringComparer.Ordinal)))
        {
            return false;
        }

        return OptionalArray(root, "response_types", ["code"]) && SupportsReviewedGrants(root, registration.AllowRefresh);
    }

    private static bool SupportsReviewedGrants(JsonElement root, bool refresh)
    {
        // Publisher capabilities do not grant runtime permissions. Omission has
        // the RFC 7591 authorization_code default, never an implicit refresh grant.
        if (!root.TryGetProperty("grant_types", out var values)) return !refresh;
        if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() is < 1 or > 3) return false;
        var grants = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not
                ("authorization_code" or "refresh_token" or "urn:ietf:params:oauth:grant-type:device_code"
                    or "urn:ietf:params:oauth:grant-type:jwt-bearer") ||
                !grants.Add(value.GetString()!)) return false;
        }

        return grants.Contains("authorization_code") && (!refresh || grants.Contains("refresh_token"));
    }

    private static bool Matches(JsonElement root, string name, string value)
        => root.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String && item.GetString() == value;

    private static bool SupportsReviewedPublicClient(JsonElement root)
    {
        // The reviewed registration and token endpoint still allow only public
        // clients with PKCE. New CIMD documents advertise a capability set; the
        // legacy singular field is a preference, not an additional server method.
        if (!root.TryGetProperty("token_endpoint_auth_methods_supported", out var supported))
            return Matches(root, "token_endpoint_auth_method", "none");

        if (supported.ValueKind != JsonValueKind.Array || supported.GetArrayLength() is < 1 or > 8)
            return false;

        var methods = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in supported.EnumerateArray())
        {
            if (method.ValueKind != JsonValueKind.String || method.GetString() is not { Length: > 0 and <= 64 } name ||
                name.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-')) ||
                !methods.Add(name)) return false;
        }

        if (!methods.Contains("none")) return false;
        return !root.TryGetProperty("token_endpoint_auth_method", out var preference) ||
            preference.ValueKind == JsonValueKind.String && methods.Contains(preference.GetString()!);
    }

    private static bool OptionalArray(JsonElement root, string name, string[] permitted)
    {
        if (!root.TryGetProperty(name, out var values))
        {
            return true;
        }

        return values.ValueKind == JsonValueKind.Array && values.GetArrayLength() == permitted.Length &&
            values.EnumerateArray().All(value => value.ValueKind == JsonValueKind.String) &&
            values.EnumerateArray().Select(value => value.GetString()).Order(StringComparer.Ordinal)
                .SequenceEqual(permitted.Order(StringComparer.Ordinal));
    }

    public void Dispose()
    {
        client.Dispose();
    }
}
