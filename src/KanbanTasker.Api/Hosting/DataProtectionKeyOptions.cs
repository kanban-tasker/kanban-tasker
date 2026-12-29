namespace KanbanTasker.Api.Hosting;

/// <summary>Explicit shared keys with opt-in migration of existing hosted key material.</summary>
public sealed class DataProtectionKeyOptions
{
    public const string SectionName = "DataProtection";
    public const string ExistingAppServiceKeyDirectory = "/home/ASP.NET/DataProtection-Keys";

    public string? KeyDirectory { get; init; }
    public string? ApplicationName { get; init; }
    public string? AzureBlobUri { get; init; }
    public string? AzureKeyIdentifier { get; init; }
    public string? ManagedIdentityClientId { get; init; }
    public bool ExistingKeyMigrationVerified { get; init; }
    public bool UseExistingAppServiceKeyRing { get; init; }

    public bool UsesAzure => AzureBlobUri is not null || AzureKeyIdentifier is not null;

    public bool IsExplicit => KeyDirectory is not null || ApplicationName is not null || UsesAzure
        || ManagedIdentityClientId is not null || ExistingKeyMigrationVerified || UseExistingAppServiceKeyRing;

    public void Validate(bool isAppService)
    {
        if (!IsExplicit) return;
        if (UseExistingAppServiceKeyRing)
        {
            ValidateExistingAppServiceKeyRing();
            return;
        }
        if (UsesAzure)
        {
            ValidateAzure(isAppService);
            return;
        }
        if (ManagedIdentityClientId is not null || ExistingKeyMigrationVerified)
            throw new InvalidOperationException("Azure key options require an explicit Azure key store.");
        if (isAppService)
            throw new InvalidOperationException("Existing App Service key location and application discriminator cannot be overridden without a separate key migration.");
        if (string.IsNullOrWhiteSpace(KeyDirectory) || !Path.IsPathFullyQualified(KeyDirectory) ||
            KeyDirectory.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
            string.IsNullOrWhiteSpace(ApplicationName) || ApplicationName.Length > 128 ||
            ApplicationName != ApplicationName.Trim() || ApplicationName.Any(char.IsControl))
            throw new InvalidOperationException("Explicit Data Protection requires an absolute key directory and a stable application name of at most 128 characters.");
    }

    private void ValidateExistingAppServiceKeyRing()
    {
        if (KeyDirectory != ExistingAppServiceKeyDirectory || UsesAzure ||
            ManagedIdentityClientId is not null || ExistingKeyMigrationVerified ||
            string.IsNullOrWhiteSpace(ApplicationName) || ApplicationName.Length > 128 ||
            ApplicationName != ApplicationName.Trim() || ApplicationName.Any(char.IsControl))
            throw new InvalidOperationException("Existing App Service keys require the unchanged shared directory and an expected application identity, without Azure migration options.");
    }

    private void ValidateAzure(bool isAppService)
    {
        if (KeyDirectory is not null || string.IsNullOrWhiteSpace(ApplicationName) || ApplicationName.Length > 128
            || ApplicationName != ApplicationName.Trim() || ApplicationName.Any(char.IsControl)
            || (ManagedIdentityClientId is not null && !Guid.TryParse(ManagedIdentityClientId, out _)))
            throw new InvalidOperationException("Azure shared keys require one key store, a stable application name and valid managed identity.");
        if (isAppService && !ExistingKeyMigrationVerified)
            throw new InvalidOperationException("Migrate and verify existing hosted keys and application identity before selecting Azure shared keys.");

        var blob = RequireAzureUri(AzureBlobUri, ".blob.core.windows.net");
        if (blob.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Length < 2)
            throw new InvalidOperationException("Azure shared key storage requires a container and blob path.");
        var key = RequireAzureUri(AzureKeyIdentifier, ".vault.azure.net");
        var parts = key.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || parts[0] != "keys" || parts[1].Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-'))
            throw new InvalidOperationException("Azure key protection requires a versionless Key Vault key identifier.");
    }

    private static Uri RequireAzureUri(string? value, string suffix)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https"
            || !uri.IsDefaultPort || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0
            || !uri.Host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || uri.Host.Length <= suffix.Length)
            throw new InvalidOperationException("Azure shared keys require HTTPS resource URIs without credentials or query strings.");
        return uri;
    }
}
