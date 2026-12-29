using Azure.Identity;
using Azure.Security.KeyVault.Keys.Cryptography;
using Azure.Storage.Blobs;
using Microsoft.AspNetCore.DataProtection;

namespace KanbanTasker.Api.Hosting;

internal static class AzureSharedDataProtection
{
    public static void Configure(IDataProtectionBuilder protection, DataProtectionKeyOptions options)
    {
        var identity = options.ManagedIdentityClientId is { } clientId
            ? ManagedIdentityId.FromUserAssignedClientId(clientId) : ManagedIdentityId.SystemAssigned;
        var credentialOptions = new ManagedIdentityCredentialOptions(identity);
        credentialOptions.Retry.MaxRetries = 0;
        credentialOptions.Retry.NetworkTimeout = TimeSpan.FromSeconds(5);
        var credential = new ManagedIdentityCredential(credentialOptions);
        var blobOptions = new BlobClientOptions();
        blobOptions.Retry.MaxRetries = 1;
        blobOptions.Retry.NetworkTimeout = TimeSpan.FromSeconds(5);
        blobOptions.Diagnostics.IsLoggingContentEnabled = false;
        var keyOptions = new CryptographyClientOptions();
        keyOptions.Retry.MaxRetries = 1;
        keyOptions.Retry.NetworkTimeout = TimeSpan.FromSeconds(5);
        keyOptions.Diagnostics.IsLoggingContentEnabled = false;

        protection.SetApplicationName(options.ApplicationName!)
            .PersistKeysToAzureBlobStorage(new BlobClient(new Uri(options.AzureBlobUri!), credential, blobOptions))
            .ProtectKeysWithAzureKeyVault(new Uri(options.AzureKeyIdentifier!), new KeyResolver(credential, keyOptions));
    }
}
