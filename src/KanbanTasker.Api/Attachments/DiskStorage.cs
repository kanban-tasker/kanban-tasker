using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Workspaces;
using Microsoft.AspNetCore.DataProtection;

namespace KanbanTasker.Api.Attachments;

// Only one admitted host. Durable claim files fence export attempts across restarts.
// Neither a user filename nor a blob name ever becomes a path component.
public sealed class DiskStorage : IAttachmentStorage, IWorkspaceExportArtifactStorage
{
    private readonly string root;
    private readonly object gate = new();
    private readonly HashSet<string> writing = [];
    private readonly S3Objects? remote;
    private readonly TimeProvider clock;
    private readonly string origin;
    private readonly ITimeLimitedDataProtector protector;
    public string ContainerName => remote == null ? "local" : "s3";
    public bool IsConfigured => true;
    public sealed record Grant(string Key, long? Length, string ContentType);
    private sealed record Lease(string Id, DateTimeOffset Until);

    public sealed record TransferOrigin
    {
        public string Value { get; }

        public TransferOrigin(IConfiguration config, bool development)
        {
            var value = config["Installation:ApiOrigin"];
            if (value is null && string.Equals(config["Authentication:Mode"] ?? "Oidc", "Oidc", StringComparison.OrdinalIgnoreCase))
                value = config["Authentication:Oidc:ApiOrigin"];
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
                !(uri.Scheme == "https" || (development && uri.IsLoopback && uri.Scheme == "http")) ||
                uri.UserInfo.Length != 0 || value != uri.GetLeftPart(UriPartial.Authority))
                throw new InvalidOperationException("Set Installation:ApiOrigin to the HTTPS API origin for private transfers. HTTP is limited to Development loopback.");
            Value = value;
        }
    }

    public DiskStorage(IConfiguration config, IDataProtectionProvider keys, TimeProvider clock, IWebHostEnvironment environment, TransferOrigin transferOrigin, S3Objects? remote = null)
    {
        this.clock = clock;
        this.remote = remote;
        root = Path.GetFullPath(config["Attachments:Root"]!);
        var web = Path.GetFullPath(environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot"));
        if (root.Equals(web, StringComparison.OrdinalIgnoreCase) ||
            root.StartsWith(Path.TrimEndingDirectorySeparator(web) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Storage must be private, outside the web root.");
        origin = transferOrigin.Value;
        protector = keys.CreateProtector("Community.Storage.V1", root).ToTimeLimitedDataProtector();
        Directory.CreateDirectory(root);
        var policyFile = Path.Combine(root, ".provider");
        var target = remote == null ? "LocalFileSystem" : string.Join("|", "S3Compatible",
            config["Attachments:S3:Endpoint"], config["Attachments:S3:Bucket"], config["Attachments:S3:Prefix"] ?? "community");
        if (File.Exists(policyFile) && File.ReadAllText(policyFile) != target)
            throw new InvalidOperationException("Use a different private metadata directory for each object store.");
        File.WriteAllText(policyFile, target);
    }

    private string PathFor(string key) => Path.Combine(root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))));

    private Task<AttachmentStorageLink> Issue(Grant grant, DateTimeOffset expiresAt)
    {
        var token = protector.Protect(JsonSerializer.Serialize(grant), expiresAt);
        return Task.FromResult(new AttachmentStorageLink(new Uri($"{origin}/transfers?grant={token}"), expiresAt,
            new Dictionary<string,string>()));
    }

    public Grant? ReadGrant(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 8192) return null;
        try { return JsonSerializer.Deserialize<Grant>(protector.Unprotect(value)); }
        catch (CryptographicException) { return null; }
    }

    public Task<AttachmentStorageLink> CreateUploadLinkAsync(string key, string type, DateTimeOffset expiry, CancellationToken ct) =>
        throw new InvalidOperationException("A length is required for a private upload.");

    public Task<AttachmentStorageLink> CreateSizedUploadLinkAsync(string key, long sizeBytes, string type, DateTimeOffset expiry, CancellationToken ct) =>
        Issue(new(key, sizeBytes, type), expiry);

    public Task<AttachmentStorageLink> CreateDownloadLinkAsync(string key, DateTimeOffset expiry, CancellationToken ct) =>
        Issue(new(key, null, ""), expiry);

    public Task<AttachmentStorageProperties> GetPropertiesAsync(string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var path = PathFor(key);
            if (!File.Exists(path) || File.Exists(path + ".removed")) throw new AttachmentStorageNotFoundException(key);
            return Task.FromResult(new AttachmentStorageProperties(
                remote == null ? new FileInfo(path).Length : JsonSerializer.Deserialize<long>(File.ReadAllText(path)),
                File.ReadAllText(path + ".type"), '"' + Path.GetFileName(path) + '"'));
        }
    }

    public async Task<AttachmentStorageDownload> OpenReadAsync(string key, CancellationToken ct)
    {
        var info = await GetPropertiesAsync(key, ct);
        if (remote != null)
            return new(await remote.ReadAsync(Path.GetFileName(PathFor(key)), ct), info.ContentType, info.SizeBytes);
        try
        {
            return new(new FileStream(PathFor(key), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan), info.ContentType, info.SizeBytes);
        }
        catch (FileNotFoundException) { throw new AttachmentStorageNotFoundException(key); }
    }

    public Task WriteAsync(string key, Stream content, string contentType, CancellationToken ct) =>
        CommitAsync(key, content, contentType, null, null, ct);

    public async Task CommitAsync(string key, Stream stream, string type, long? length, string? leaseId, CancellationToken ct)
    {
        var path = PathFor(key);
        lock (gate)
        {
            if (leaseId != null) CheckLease(path, leaseId);
            if (File.Exists(path) || File.Exists(path + ".removed") || !writing.Add(path))
                throw new InvalidOperationException("Write no longer admitted.");
        }
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                await stream.CopyToAsync(output, ct);
                if (length.HasValue && output.Length != length) throw new InvalidDataException("Content length mismatch.");
                await output.FlushAsync(ct);
            }
            if (remote != null)
            {
                var size = new FileInfo(temp).Length;
                await remote.PutAsync(Path.GetFileName(path), temp, ct);
                // This directory is a durable index even when the bytes are remote.
                await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(size), ct);
            }
            lock (gate)
            {
                ct.ThrowIfCancellationRequested();
                if (leaseId != null) CheckLease(path, leaseId);
                if (File.Exists(path) || File.Exists(path + ".removed")) throw new InvalidOperationException("Write no longer admitted.");
                File.WriteAllText(path + ".type", type);
                File.Move(temp, path);
            }
        }
        finally
        {
            lock (gate) writing.Remove(path);
            File.Delete(temp);
        }
    }

    public async Task DeleteAsync(string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = PathFor(key);
        lock (gate)
        {
            File.WriteAllText(path + ".removed", "");
            if (writing.Contains(path)) throw new IOException("Retry deletion after the active upload finishes.");
            File.Delete(path);
            File.Delete(path + ".type");
        }
        if (remote != null) await remote.DeleteAsync(Path.GetFileName(path), ct);
    }

    public Task CreateAsync(string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var path = PathFor(key);
            if (File.Exists(path) || File.Exists(path + ".removed")) throw new InvalidOperationException("Attempt already used.");
            using var handle = new FileStream(path + ".claim", FileMode.CreateNew);
            JsonSerializer.Serialize(handle, new Lease("", DateTimeOffset.MinValue));
        }
        return Task.CompletedTask;
    }

    private static Lease Claim(string path) => JsonSerializer.Deserialize<Lease>(File.ReadAllText(path + ".claim"))!;

    private void CheckLease(string path, string id)
    {
        var current = Claim(path);
        if (string.IsNullOrWhiteSpace(id) || current.Id != id || current.Until <= clock.GetUtcNow())
            throw new InvalidOperationException("Export lease lost.");
    }

    private void SetLease(string path, string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        File.WriteAllText(path + ".next", JsonSerializer.Serialize(new Lease(id, clock.GetUtcNow().AddMinutes(1))));
        File.Move(path + ".next", path + ".claim", true);
    }

    public Task AcquireAsync(string key, string id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var path = PathFor(key);
            if (File.Exists(path + ".removed") || Claim(path).Id != "") throw new InvalidOperationException("Export already claimed.");
            SetLease(path, id);
        }
        return Task.CompletedTask;
    }

    public Task RenewAsync(string key, string id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            var path = PathFor(key);
            CheckLease(path, id);
            SetLease(path, id);
        }
        return Task.CompletedTask;
    }

    public Task WriteAsync(string key, string id, Stream content, CancellationToken ct) =>
        CommitAsync(key, content, "application/zip", null, id, ct);

    public async Task<WorkspaceExportArtifactDeleteResult> DeleteWithNewLeaseAsync(string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = PathFor(key);
        lock (gate)
        {
            if (!File.Exists(path + ".claim"))
                return WorkspaceExportArtifactDeleteResult.MissingRequiresCreationEvidence;
            if (writing.Contains(path) || Claim(path).Until > clock.GetUtcNow())
                return WorkspaceExportArtifactDeleteResult.WriterStillOwnsLease;
            File.WriteAllText(path + ".removed", "");
        }
        await DeleteAsync(key, ct);
        lock (gate) File.Delete(path + ".claim");
        return WorkspaceExportArtifactDeleteResult.Deleted;
    }
}
