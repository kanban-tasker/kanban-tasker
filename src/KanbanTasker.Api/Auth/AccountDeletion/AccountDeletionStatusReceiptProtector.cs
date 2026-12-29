using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace KanbanTasker.Api.Auth;

/// <summary>Read-only operation status capability. It is never an authentication/session credential.</summary>
public sealed class AccountDeletionStatusReceiptProtector(IDataProtectionProvider protection, TimeProvider clock)
{
    private const int MaximumLength = 2048;
    private readonly IDataProtector protector = protection.CreateProtector("KanbanTasker.AccountDeletion.StatusReceipt", "v1");

    public string Protect(long operationId, int accountId, DateTimeOffset acceptedAt)
    {
        var receipt = new AccountDeletionStatusReceipt(operationId, accountId, acceptedAt, acceptedAt.AddDays(7));
        Validate(receipt);
        var encrypted = protector.Protect(JsonSerializer.Serialize(receipt));
        if (encrypted.Length > MaximumLength) throw new CryptographicException("Deletion status receipt exceeds its permitted size.");
        return encrypted;
    }

    public AccountDeletionStatusReceipt Unprotect(string receipt)
    {
        if (string.IsNullOrWhiteSpace(receipt) || receipt.Length > MaximumLength)
            throw new CryptographicException("Deletion status receipt is unavailable.");
        try
        {
            var decoded = JsonSerializer.Deserialize<AccountDeletionStatusReceipt>(protector.Unprotect(receipt))
                ?? throw new CryptographicException("Deletion status receipt is invalid.");
            Validate(decoded);
            return decoded;
        }
        catch (JsonException)
        {
            throw new CryptographicException("Deletion status receipt is invalid.");
        }
    }

    private void Validate(AccountDeletionStatusReceipt receipt)
    {
        var now = clock.GetUtcNow();
        if (receipt.Version != 1 || receipt.OperationId < 1 || receipt.AccountId < 1
            || receipt.AcceptedAt > now.AddMinutes(1) || receipt.ExpiresAt <= now
            || receipt.ExpiresAt - receipt.AcceptedAt != TimeSpan.FromDays(7))
            throw new CryptographicException("Deletion status receipt is invalid or expired.");
    }
}

public sealed record AccountDeletionStatusReceipt(
    long OperationId, int AccountId, DateTimeOffset AcceptedAt, DateTimeOffset ExpiresAt, int Version = 1);
