using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace KanbanTasker.Api.Mcp.Hosting;

public sealed class McpCertificateSource
{
    public string? Path { get; set; }
    public string? Password { get; set; }
    public string? Thumbprint { get; set; }
}

/// <summary>Explicit persistent module keys; never creates or borrows application keys.</summary>
internal sealed class McpCertificates : IDisposable
{
    private readonly List<X509Certificate2> owned = [];

    public IReadOnlyList<X509Certificate2> Signing { get; private set; } = [];
    public IReadOnlyList<X509Certificate2> Encryption { get; private set; } = [];

    public static McpCertificates Load(McpOptions options)
    {
        var certificates = new McpCertificates();
        try
        {
            certificates.Signing = certificates.LoadGroup(options.SigningCertificates);
            certificates.Encryption = certificates.LoadGroup(options.EncryptionCertificates);
            var signingKeys = certificates.Signing.Select(KeyIdentity).ToHashSet(StringComparer.Ordinal);
            if (certificates.Encryption.Any(certificate => signingKeys.Contains(KeyIdentity(certificate))))
            {
                throw new InvalidOperationException("MCP signing and encryption keys must be distinct.");
            }

            return certificates;
        }
        catch
        {
            certificates.Dispose();
            throw;
        }
    }

    private X509Certificate2[] LoadGroup(McpCertificateSource[] sources)
    {
        if (sources is not { Length: >= 1 and <= 3 } || sources.Any(source => source is null))
        {
            throw new InvalidOperationException("MCP requires one to three non-null persistent certificate sources per purpose.");
        }

        return sources.Select(LoadCertificate).ToArray();
    }

    private X509Certificate2 LoadCertificate(McpCertificateSource source)
    {
        var fromFile = !string.IsNullOrWhiteSpace(source.Path);
        var fromStore = !string.IsNullOrWhiteSpace(source.Thumbprint);
        if (fromFile == fromStore || (fromFile && !System.IO.Path.IsPathFullyQualified(source.Path!)))
        {
            throw new InvalidOperationException("Choose an absolute certificate path or an exact store thumbprint.");
        }

        var certificate = fromFile
            ? X509CertificateLoader.LoadPkcs12FromFile(source.Path!, source.Password, X509KeyStorageFlags.EphemeralKeySet)
            : ReadStoreCertificate(source.Thumbprint!);
        owned.Add(certificate);
        using var key = certificate.GetRSAPrivateKey();
        var now = DateTime.UtcNow;
        if (key is null || key.KeySize < 2048 || certificate.NotBefore.ToUniversalTime() > now ||
            certificate.NotAfter.ToUniversalTime() <= now.AddMinutes(5))
        {
            throw new InvalidOperationException("MCP requires currently valid RSA private keys of at least 2048 bits.");
        }

        return certificate;
    }

    private static X509Certificate2 ReadStoreCertificate(string thumbprint)
    {
        if (thumbprint.Length != 40 || !thumbprint.All(Uri.IsHexDigit))
        {
            throw new InvalidOperationException("Invalid certificate thumbprint.");
        }

        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        var matches = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
        if (matches.Count != 1)
        {
            foreach (var match in matches)
            {
                match.Dispose();
            }

            throw new InvalidOperationException("The configured MCP certificate is unavailable or ambiguous.");
        }

        return matches[0];
    }

    private static string KeyIdentity(X509Certificate2 certificate)
    {
        using var key = certificate.GetRSAPublicKey()!;
        return Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo()));
    }

    public void Dispose()
    {
        foreach (var certificate in owned)
        {
            certificate.Dispose();
        }

        owned.Clear();
    }
}
