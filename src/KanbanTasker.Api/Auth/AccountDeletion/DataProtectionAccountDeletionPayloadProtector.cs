using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using KanbanTasker.Application.Account;
using Microsoft.AspNetCore.DataProtection;

namespace KanbanTasker.Api.Auth;

public sealed class DataProtectionAccountDeletionPayloadProtector(IDataProtectionProvider provider)
    : IAccountDeletionPayloadProtector
{
    public string Protect(int accountId, AccountDeletionRecoveryPayload payload)
    {
        Validate(accountId, payload);
        var json = JsonSerializer.Serialize(payload);
        if (json.Length > 64_000) throw new InvalidDataException("Account deletion recovery payload exceeds its bound.");
        var encrypted = ForAccount(accountId).Protect(json);
        if (encrypted.Length > 128_000) throw new InvalidDataException("Encrypted deletion recovery payload exceeds its bound.");
        return encrypted;
    }

    public AccountDeletionRecoveryPayload Unprotect(int accountId, string encryptedPayload)
    {
        if (accountId < 1 || string.IsNullOrWhiteSpace(encryptedPayload) || encryptedPayload.Length > 128_000)
            throw new CryptographicException("Account deletion recovery material is unavailable.");
        var json = ForAccount(accountId).Unprotect(encryptedPayload);
        if (json.Length > 64_000) throw new CryptographicException("Account deletion recovery material exceeds its bound.");
        var payload = JsonSerializer.Deserialize<AccountDeletionRecoveryPayload>(json)
            ?? throw new CryptographicException("Account deletion recovery material is invalid.");
        Validate(accountId, payload);
        return payload;
    }

    private static void Validate(int accountId, AccountDeletionRecoveryPayload payload)
    {
        if (accountId < 1 || payload.Version != 1 || payload.RecipientEmail is null || payload.DisplayName is null
            || payload.BillingStatus is { } status && status.AccountId != accountId.ToString(CultureInfo.InvariantCulture)
            || payload.AppleAuthorization is not null && payload.AppleToken is not null)
            throw new InvalidDataException("Account deletion recovery material has inconsistent ownership or stage.");
    }

    private IDataProtector ForAccount(int accountId) => provider.CreateProtector(
        "KanbanTasker.AccountDeletion.Recovery", "v1", accountId.ToString(CultureInfo.InvariantCulture));
}
