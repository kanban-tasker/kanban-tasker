using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Services.OneDrive;

public sealed class OneDriveBackupService : IOneDriveBackupService
{
    private const string BackupFileName = "kanban-tasker-backup.zip";
    private const string AppFolderItemUrl = "https://graph.microsoft.com/v1.0/me/drive/special/approot:/" + BackupFileName;
    private const string AppFolderContentUrl = AppFolderItemUrl + ":/content";
    private const string AppFolderUploadSessionUrl = AppFolderItemUrl + ":/createUploadSession";
    private const long SimpleUploadLimitBytes = 4L * 1024L * 1024L;
    private const int UploadChunkSizeBytes = 5 * 1024 * 1024;

    private readonly IGraphAuthService _authService;
    private readonly IBackupPackageService _backupPackageService;
    private readonly HttpClient _httpClient;

    public OneDriveBackupService(
        IGraphAuthService authService,
        IBackupPackageService backupPackageService,
        HttpClient httpClient)
    {
        _authService = authService;
        _backupPackageService = backupPackageService;
        _httpClient = httpClient;
    }

    public async Task<BackupMetadata?> GetBackupMetadataAsync(CancellationToken cancellationToken = default)
    {
        using var request = await CreateRequestAsync(HttpMethod.Get, AppFolderItemUrl);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        await EnsureGraphSuccessAsync(response, "read OneDrive backup metadata", cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        var lastModified = root.TryGetProperty("lastModifiedDateTime", out var modifiedElement) &&
            DateTimeOffset.TryParse(modifiedElement.GetString(), out var parsedModified)
                ? parsedModified
                : (DateTimeOffset?)null;
        var size = root.TryGetProperty("size", out var sizeElement) ? sizeElement.GetInt64() : 0;
        var webUrl = root.TryGetProperty("webUrl", out var webUrlElement)
            ? webUrlElement.GetString() ?? "OneDrive app folder"
            : "OneDrive app folder";

        return new BackupMetadata(lastModified, size, webUrl);
    }

    public async Task BackupAsync(CancellationToken cancellationToken = default, IProgress<string>? progress = null)
    {
        var packagePath = await _backupPackageService.CreateBackupPackageAsync(cancellationToken, progress);
        try
        {
            var packageInfo = new FileInfo(packagePath);
            if (packageInfo.Length > SimpleUploadLimitBytes)
            {
                await UploadLargeBackupAsync(packagePath, packageInfo.Length, cancellationToken, progress);
                return;
            }

            progress?.Report($"Uploading {FormatBytes(packageInfo.Length)} backup to OneDrive...");
            await using var stream = File.OpenRead(packagePath);
            using var request = await CreateRequestAsync(HttpMethod.Put, AppFolderContentUrl);
            request.Content = new StreamContent(stream);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            await EnsureGraphSuccessAsync(response, "upload OneDrive backup", cancellationToken);
        }
        finally
        {
            DeleteTemporaryPackage(packagePath);
        }
    }

    public async Task RestoreAsync(CancellationToken cancellationToken = default, IProgress<string>? progress = null)
    {
        var tempPackage = Path.Combine(Path.GetTempPath(), $"kanban-tasker-restore-{Guid.NewGuid():N}.zip");
        try
        {
            progress?.Report("Downloading backup from OneDrive...");
            using var request = await CreateRequestAsync(HttpMethod.Get, AppFolderContentUrl);
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            await EnsureGraphSuccessAsync(response, "download OneDrive backup", cancellationToken);

            await using (var output = File.Create(tempPackage))
            {
                await response.Content.CopyToAsync(output, cancellationToken);
            }

            progress?.Report("Preparing restore...");
            await _backupPackageService.StageRestorePackageAsync(tempPackage, cancellationToken);
        }
        finally
        {
            DeleteTemporaryPackage(tempPackage);
        }
    }

    public async Task DeleteBackupAsync(CancellationToken cancellationToken = default)
    {
        using var request = await CreateRequestAsync(HttpMethod.Delete, AppFolderItemUrl);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return;
        }

        await EnsureGraphSuccessAsync(response, "delete OneDrive backup", cancellationToken);
    }

    private async Task<HttpRequestMessage> CreateRequestAsync(HttpMethod method, string url)
    {
        var token = await _authService.GetAccessTokenAsync();
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private async Task UploadLargeBackupAsync(
        string packagePath,
        long packageSize,
        CancellationToken cancellationToken,
        IProgress<string>? progress)
    {
        progress?.Report($"Creating OneDrive upload session for {FormatBytes(packageSize)} backup...");
        var uploadUrl = await CreateUploadSessionAsync(cancellationToken);
        var buffer = new byte[UploadChunkSizeBytes];

        try
        {
            await using var stream = File.OpenRead(packagePath);
            var uploadTimer = Stopwatch.StartNew();
            long offset = 0;
            while (offset < packageSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var bytesRead = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                if (bytesRead == 0)
                {
                    break;
                }

                using var content = new ByteArrayContent(buffer, 0, bytesRead);
                content.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + bytesRead - 1, packageSize);
                content.Headers.ContentLength = bytesRead;

                using var request = new HttpRequestMessage(HttpMethod.Put, uploadUrl)
                {
                    Content = content
                };
                using var response = await _httpClient.SendAsync(request, cancellationToken);
                if (response.StatusCode == HttpStatusCode.Accepted || response.IsSuccessStatusCode)
                {
                    offset += bytesRead;
                    var bytesPerSecond = uploadTimer.Elapsed.TotalSeconds > 0
                        ? offset / uploadTimer.Elapsed.TotalSeconds
                        : 0;
                    progress?.Report(
                        $"Uploading backup to OneDrive... {FormatBytes(offset)} of {FormatBytes(packageSize)} ({Math.Min(100, (offset * 100) / packageSize)}%) at {FormatBytesPerSecond(bytesPerSecond)}");
                    continue;
                }

                await EnsureGraphSuccessAsync(response, "upload OneDrive backup", cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            await TryCancelUploadSessionAsync(uploadUrl);
            throw;
        }
    }

    private async Task<string> CreateUploadSessionAsync(CancellationToken cancellationToken)
    {
        using var request = await CreateRequestAsync(HttpMethod.Post, AppFolderUploadSessionUrl);
        request.Content = new StringContent(
            """
            {
              "item": {
                "@microsoft.graph.conflictBehavior": "replace",
                "name": "kanban-tasker-backup.zip"
              }
            }
            """,
            Encoding.UTF8,
            "application/json");

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        await EnsureGraphSuccessAsync(response, "create OneDrive upload session", cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (document.RootElement.TryGetProperty("uploadUrl", out var uploadUrlElement) &&
            !string.IsNullOrWhiteSpace(uploadUrlElement.GetString()))
        {
            return uploadUrlElement.GetString()!;
        }

        throw new InvalidOperationException("Could not create OneDrive upload session. Graph did not return an upload URL.");
    }

    private async Task TryCancelUploadSessionAsync(string uploadUrl)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, uploadUrl);
            using var _ = await _httpClient.SendAsync(request);
        }
        catch
        {
            // Best effort cleanup. The upload session expires automatically if this fails.
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB"];
        var size = (double)bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes} {units[unit]}"
            : $"{size:0.#} {units[unit]}";
    }

    private static string FormatBytesPerSecond(double bytesPerSecond)
    {
        if (bytesPerSecond <= 0)
        {
            return "calculating speed";
        }

        string[] units = ["bytes/s", "KB/s", "MB/s", "GB/s"];
        var size = bytesPerSecond;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytesPerSecond:0} {units[unit]}"
            : $"{size:0.0} {units[unit]}";
    }

    private static async Task EnsureGraphSuccessAsync(HttpResponseMessage response, string action, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var graphError = TryReadGraphError(body);
        if (response.StatusCode == HttpStatusCode.BadRequest
            && graphError.Message.Contains("Tenant does not have a SPO license", StringComparison.OrdinalIgnoreCase))
        {
            throw new OneDriveCapabilityException(
                OneDriveCapabilityIssue.SharePointOnlineLicenseRequired,
                "OneDrive backup is not available for this Microsoft account because its organization has not enabled SharePoint Online or OneDrive. Ask a Microsoft 365 administrator to assign this account a license that includes OneDrive, then sign out and sign in again. Your Kanban Tasker data is unaffected.");
        }

        var graphCode = string.IsNullOrWhiteSpace(graphError.Code)
            ? string.Empty
            : $" ({graphError.Code})";
        throw new InvalidOperationException(
            $"Could not {action}. Microsoft Graph returned {(int)response.StatusCode} {response.ReasonPhrase}{graphCode}.");
    }

    private static GraphError TryReadGraphError(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("error", out var error))
            {
                return GraphError.Empty;
            }

            var code = error.TryGetProperty("code", out var codeElement)
                ? codeElement.GetString() ?? string.Empty
                : string.Empty;
            var message = error.TryGetProperty("message", out var messageElement)
                ? messageElement.GetString() ?? string.Empty
                : string.Empty;
            return new GraphError(code, message);
        }
        catch (JsonException)
        {
            return GraphError.Empty;
        }
    }

    private sealed record GraphError(string Code, string Message)
    {
        public static GraphError Empty { get; } = new(string.Empty, string.Empty);
    }

    private static void DeleteTemporaryPackage(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best effort. BackupPackageService prunes abandoned Kanban-owned artifacts.
        }
    }
}
