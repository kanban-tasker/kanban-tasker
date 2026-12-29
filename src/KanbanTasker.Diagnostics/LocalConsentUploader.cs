using System.Net.Http.Json;

namespace KanbanTasker.Diagnostics;

/// <summary>Prototype transport: numeric loopback only, redirects forbidden, and no raw attachments.</summary>
public sealed class LocalConsentUploader
{
    private readonly IncidentStore store;
    public LocalConsentUploader(IncidentStore store) => this.store = store;

    public async Task<bool> SendAsync(Guid id, Uri endpoint, CancellationToken cancellationToken = default)
    {
        if (endpoint.Scheme != "http" || endpoint.Host != "127.0.0.1" ||
            endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
            throw new ArgumentException("The prototype permits only a numeric loopback HTTP receiver.", nameof(endpoint));
        var record = store.Get(id);
        if (record?.Decision != ReportDecision.Approved || !ReportValidation.IsValid(record.Report) || !IncidentStore.IsRetained(record.Report)) return false;
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
            request.Headers.Add("Idempotency-Key", id.ToString("N"));
            request.Content = JsonContent.Create(record.Report);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode) return false;
            if (response.Content.Headers.ContentLength > 4096) return false;
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var buffer = new byte[4097]; var length = 0;
            while (length < buffer.Length)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(length), timeout.Token);
                if (count == 0) break;
                length += count;
            }
            if (length > 4096) return false;
            var receipt = System.Text.Json.JsonSerializer.Deserialize<Receipt>(buffer.AsSpan(0, length), new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return receipt?.ReportId == id && (store.Decide(id, ReportDecision.Sent) || store.Get(id)?.Decision == ReportDecision.Sent);
        }
        catch (HttpRequestException) { return false; }
        catch (System.Text.Json.JsonException) { return false; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public sealed record Receipt(Guid ReportId);
}
