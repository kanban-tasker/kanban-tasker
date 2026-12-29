using KanbanTasker.Shared.Services;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient(HttpClient httpClient, IBackendSessionService? backendSession = null)
{
    public string ApiOrigin => httpClient.BaseAddress?.GetLeftPart(UriPartial.Authority)
        ?? throw new InvalidOperationException("The Kanban API origin is not configured.");

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    internal KanbanApiClient(HttpClient httpClient, HttpClient blobTransferHttpClient)
        : this(httpClient)
    {
        _blobTransferHttpClient = blobTransferHttpClient;
    }

    internal KanbanApiClient(HttpClient httpClient, TimeProvider capabilityClock)
        : this(httpClient)
    {
        _capabilityClock = capabilityClock;
    }

    private static string BuildQuery(IReadOnlyDictionary<string, object?> values)
    {
        var parameters = new List<string>();
        foreach (var (key, value) in values)
        {
            if (value is null)
            {
                continue;
            }

            var stringValue = value switch
            {
                DateTimeOffset date => date.ToString("O"),
                _ => value.ToString()
            };
            if (string.IsNullOrWhiteSpace(stringValue))
            {
                continue;
            }

            parameters.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(stringValue)}");
        }

        return parameters.Count == 0 ? string.Empty : $"?{string.Join('&', parameters)}";
    }

    private async Task<HttpResponseMessage> SendAccountRequestAsync(HttpMethod method, string path,
        HttpContent? content, string? accountAccessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };

        if (accountAccessToken is not null)
            request.Options.Set(ApiRequestOptions.PinnedAccessToken, accountAccessToken);

        return await httpClient.SendAsync(request, cancellationToken);
    }

    private async Task<T?> GetJsonAsync<T>(
        string path,
        CancellationToken cancellationToken,
        bool suppressUnavailableException = false,
        bool returnDefaultOnServiceUnavailable = false,
        string? accountAccessToken = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);

        if (accountAccessToken is not null)
            request.Options.Set(ApiRequestOptions.PinnedAccessToken, accountAccessToken);

        if (suppressUnavailableException)
        {
            request.Options.Set(ApiRequestOptions.SuppressUnavailableException, true);
        }

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (returnDefaultOnServiceUnavailable && response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            return default;
        }

        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
    }

    private async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw await KanbanApiException.FromResponseAsync(response, cancellationToken, backendSession?.UsesServerSignIn);
        }
    }
}
