using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.DataAccess.Mcp;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;

namespace KanbanTasker.Api.Mcp.Authentication;

public sealed record McpStoredAuthorizationRequest(
    string ClientId,
    string RedirectUri,
    string Resource,
    string Scope,
    string CodeChallenge,
    string? State,
    string? Prompt = null)
{
    public OpenIddictRequest ToProtocolRequest() => new()
    {
        ClientId = ClientId,
        RedirectUri = RedirectUri,
        [OpenIddictConstants.Parameters.Resource] = Resource,
        Scope = Scope,
        CodeChallenge = CodeChallenge,
        CodeChallengeMethod = OpenIddictConstants.CodeChallengeMethods.Sha256,
        ResponseType = OpenIddictConstants.ResponseTypes.Code,
        State = State,
        Prompt = Prompt
    };
}

/// <summary>
/// Stores a framework-validated authorization request behind an opaque handle.
/// Resuming still requires framework validation and independently verified browser sign-in.
/// </summary>
public sealed class McpAuthorizationTransactions(
    McpAuthorizationTransactionStore store,
    IDataProtectionProvider protection,
    IOptionsMonitor<McpOptions> options)
{
    private const string ProtectionPurpose = "KanbanTasker.Mcp.AuthorizationTransaction.v1";

    public async Task<string> CreateAsync(OpenIddictRequest validatedRequest, string browserBinding,
        CancellationToken cancellationToken)
    {
        var bindingHash = HashSecret(browserBinding);
        var request = Capture(validatedRequest);
        var handle = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var handleHash = HashSecret(handle);
        var epoch = options.CurrentValue.RecoveryEpoch;
        var payload = Protector(epoch, handleHash, bindingHash).Protect(JsonSerializer.Serialize(request));

        await store.CreateAsync(handleHash, bindingHash, payload, epoch, cancellationToken);
        return handle;
    }

    public async Task<McpStoredAuthorizationRequest?> ReadAsync(string handle, string browserBinding,
        CancellationToken cancellationToken)
    {
        if (!IsSecret(handle) || !IsSecret(browserBinding))
        {
            return null;
        }

        var handleHash = HashSecret(handle);
        var bindingHash = HashSecret(browserBinding);
        var epoch = options.CurrentValue.RecoveryEpoch;
        var record = await store.ReadAsync(handleHash, bindingHash, epoch, cancellationToken);
        if (record is null)
        {
            return null;
        }

        try
        {
            var json = Protector(epoch, handleHash, bindingHash).Unprotect(record.ProtectedRequest);
            return JsonSerializer.Deserialize<McpStoredAuthorizationRequest>(json);
        }
        catch (CryptographicException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Task<bool> BindAccountAsync(string handle, string browserBinding, int verifiedProfileId,
        string verifiedSessionKey, CancellationToken cancellationToken)
    {
        return store.BindAccountAsync(HashSecret(handle), HashSecret(browserBinding), options.CurrentValue.RecoveryEpoch,
            verifiedProfileId, HashSession(verifiedSessionKey), cancellationToken);
    }

    public Task<bool> ConsumeAsync(string handle, string browserBinding, int verifiedProfileId,
        string verifiedSessionKey, CancellationToken cancellationToken)
    {
        return store.ConsumeAsync(HashSecret(handle), HashSecret(browserBinding), options.CurrentValue.RecoveryEpoch,
            verifiedProfileId, HashSession(verifiedSessionKey), cancellationToken);
    }

    public McpConsentBinding BindApproval(string handle, string browserBinding, int verifiedProfileId, string verifiedSessionKey)
    {
        return new McpConsentBinding(HashSecret(handle), HashSecret(browserBinding), options.CurrentValue.RecoveryEpoch,
            verifiedProfileId, HashSession(verifiedSessionKey));
    }

    public Task<bool> DeclineAsync(string handle, string browserBinding, int verifiedProfileId,
        string verifiedSessionKey, CancellationToken cancellationToken) =>
        store.DeclineAsync(BindApproval(handle, browserBinding, verifiedProfileId, verifiedSessionKey), cancellationToken);

    private IDataProtector Protector(Guid epoch, string handleHash, string bindingHash) =>
        protection.CreateProtector(ProtectionPurpose, epoch.ToString("N"), handleHash, bindingHash);

    private static McpStoredAuthorizationRequest Capture(OpenIddictRequest request)
    {
        if (request.ResponseType != OpenIddictConstants.ResponseTypes.Code ||
            request.CodeChallengeMethod != OpenIddictConstants.CodeChallengeMethods.Sha256 ||
            request.GetResources() is not [var resource])
        {
            throw new ArgumentException("Only a validated code/PKCE authorization request can be stored.", nameof(request));
        }

        return new McpStoredAuthorizationRequest(
            Required(request.ClientId, 400),
            Required(request.RedirectUri, 2048),
            Required(resource, 500),
            Required(request.Scope, 500),
            Required(request.CodeChallenge, 128),
            request.State is { Length: > 1024 }
                ? throw new ArgumentException("The authorization state exceeds its permitted bounds.")
                : request.State,
            request.Prompt);
    }

    private static string Required(string? value, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximumLength)
        {
            throw new ArgumentException("The authorization request exceeds its permitted bounds.");
        }

        return value;
    }

    private static string HashSession(string session)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(session);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(session)));
    }

    private static string HashSecret(string secret)
    {
        if (!IsSecret(secret))
        {
            throw new ArgumentException("An authorization handle or browser binding is invalid.");
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(secret)));
    }

    private static bool IsSecret(string? value) => value is { Length: 43 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
}
