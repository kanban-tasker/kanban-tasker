using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using KanbanTasker.Application.Attachments;

namespace KanbanTasker.Api.Attachments;

// Private bucket. Credentials come only from the selected installation.
public sealed class S3Objects : IDisposable
{
    private readonly AmazonS3Client client;
    private readonly string bucket;
    private readonly string prefix;

    public S3Objects(IConfiguration config, IWebHostEnvironment environment)
    {
        var section = config.GetSection("Attachments:S3");
        string Required(string key) => !string.IsNullOrWhiteSpace(section[key]) ? section[key]!
            : throw new InvalidOperationException($"Set Attachments:S3:{key}.");
        var endpoint = new Uri(Required("Endpoint"));
        if (endpoint.GetLeftPart(UriPartial.Authority) != endpoint.AbsoluteUri.TrimEnd('/') ||
            endpoint.UserInfo.Length != 0 || (endpoint.Scheme != Uri.UriSchemeHttps &&
            !(environment.IsDevelopment() && endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback)))
            throw new InvalidOperationException("S3 requires an HTTPS origin or a loopback Development endpoint.");
        bucket = Required("Bucket");
        prefix = (section["Prefix"] ?? "community").Trim('/') + "/";
        client = new AmazonS3Client(new BasicAWSCredentials(Required("AccessKey"), Required("SecretKey")),
            new AmazonS3Config
            {
                ServiceURL = endpoint.GetLeftPart(UriPartial.Authority),
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                AuthenticationRegion = Required("Region"),
                ForcePathStyle = section.GetValue("ForcePathStyle", true)
            });
    }

    public async Task PutAsync(string name, string path, CancellationToken ct)
    {
        await client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = bucket, Key = prefix + name, FilePath = path,
            ContentType = "application/octet-stream", UseChunkEncoding = false, IfNoneMatch = "*"
        }, ct);
    }

    public async Task<Stream> ReadAsync(string name, CancellationToken ct)
    {
        try { return (await client.GetObjectAsync(bucket, prefix + name, ct)).ResponseStream; }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            throw new AttachmentStorageNotFoundException(name);
        }
    }

    public Task DeleteAsync(string name, CancellationToken ct) =>
        client.DeleteObjectAsync(bucket, prefix + name, ct);

    public void Dispose() => client.Dispose();
}
