using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;

namespace KanbanTasker.Api.Notifications;

internal static class FcmExternalAccountConfiguration
{
    private const string StsTokenUrl = "https://sts.googleapis.com/v1/token";
    private const string ImpersonationHost = "iamcredentials.googleapis.com";

    public static string AdaptForAppService(
        string externalAccountConfigJson,
        string expectedAudience,
        string identityEndpoint,
        string identityHeader)
    {
        if (string.IsNullOrWhiteSpace(externalAccountConfigJson) ||
            string.IsNullOrWhiteSpace(expectedAudience) ||
            string.IsNullOrWhiteSpace(identityEndpoint) ||
            string.IsNullOrWhiteSpace(identityHeader))
        {
            throw new InvalidOperationException("Hosted FCM workload identity configuration is incomplete.");
        }

        var root = JsonNode.Parse(externalAccountConfigJson) as JsonObject
            ?? throw new InvalidOperationException("The hosted FCM credential configuration is not a JSON object.");
        RequireExactString(root, "type", "external_account");
        RequireExactString(root, "audience", expectedAudience);
        RequireExactString(root, "token_url", StsTokenUrl);

        var impersonationUrl = ReadRequiredString(root, "service_account_impersonation_url");
        if (!Uri.TryCreate(impersonationUrl, UriKind.Absolute, out var impersonationUri) ||
            !impersonationUri.Host.Equals(ImpersonationHost, StringComparison.OrdinalIgnoreCase) ||
            impersonationUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException("The hosted FCM credential has an invalid service-account impersonation URL.");
        }

        var credentialSource = root["credential_source"] as JsonObject
            ?? throw new InvalidOperationException("The hosted FCM credential source is missing.");
        var generatedMetadataUrl = ReadRequiredString(credentialSource, "url");
        if (!Uri.TryCreate(generatedMetadataUrl, UriKind.Absolute, out var metadataUri))
        {
            throw new InvalidOperationException("The hosted FCM credential source URL is invalid.");
        }

        var query = QueryHelpers.ParseQuery(metadataUri.Query);
        var resource = query.TryGetValue("resource", out var resourceValue)
            ? resourceValue.ToString()
            : string.Empty;
        if (!resource.StartsWith("api://", StringComparison.Ordinal) || resource.Length <= "api://".Length)
        {
            throw new InvalidOperationException("The hosted FCM Azure audience resource is invalid.");
        }

        if (!Uri.TryCreate(identityEndpoint, UriKind.Absolute, out var endpointUri) ||
            endpointUri.Scheme != Uri.UriSchemeHttp && endpointUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException("The App Service managed-identity endpoint is invalid.");
        }

        credentialSource["url"] = QueryHelpers.AddQueryString(
            identityEndpoint,
            new Dictionary<string, string?>
            {
                ["api-version"] = "2019-08-01",
                ["resource"] = resource
            });
        credentialSource["headers"] = new JsonObject
        {
            ["X-IDENTITY-HEADER"] = identityHeader
        };
        credentialSource["format"] = new JsonObject
        {
            ["type"] = "json",
            ["subject_token_field_name"] = "access_token"
        };

        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }

    private static void RequireExactString(JsonObject root, string propertyName, string expected)
    {
        var actual = ReadRequiredString(root, propertyName);
        if (!actual.Equals(expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"The hosted FCM credential {propertyName} is invalid.");
        }
    }

    private static string ReadRequiredString(JsonObject root, string propertyName)
    {
        var value = root[propertyName]?.GetValue<string>();
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"The hosted FCM credential {propertyName} is missing.")
            : value;
    }
}
