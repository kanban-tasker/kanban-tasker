using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Configuration;
using Windows.Security.Credentials;

namespace KanbanTasker.WinUI.Services.AccountDeletion;

public sealed class ProtectedAccountDeletionReceiptStore(KanbanApiClient api, ClientEnvironmentOptions environment, ISettingsService settings)
    : IClientAccountDeletionReceiptStore
{
    private const int ElementNotFound = unchecked((int)0x80070490);

    private string Resource => "KanbanTaskerCommunity.AccountDeletion." + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes($"{environment.Name}|{environment.SettingsPrefix}|{api.ApiOrigin}")));

    public int? LastAccountId => settings.Get(Resource + ".LastAccount", 0) is > 0 and var accountId ? accountId : null;

    public AccountDeletionRecoveryReceipt? Read(int accountId)
    {
        try
        {
            var resource = Resource;
            var userName = accountId.ToString(System.Globalization.CultureInfo.InvariantCulture);

            // Match metadata first so an absent receipt does not throw during normal page entry.
            var credential = new PasswordVault().RetrieveAll()
                .FirstOrDefault(item => item.Resource == resource && item.UserName == userName);

            if (credential is null)
            {
                return null;
            }

            credential.RetrievePassword();
            var receipt = JsonSerializer.Deserialize<AccountDeletionRecoveryReceipt>(credential.Password);

            if (receipt is null || receipt.AccountId != accountId || string.IsNullOrWhiteSpace(receipt.OperationId)
                || !HasValidRecoveryState(receipt))
            {
                throw new InvalidOperationException("The saved deletion recovery entry is invalid. Sign in to recover its status.");
            }

            return receipt;
        }
        catch (COMException exception) when (exception.HResult == ElementNotFound)
        {
            // The credential may have been removed after the metadata snapshot.
            return null;
        }
    }

    public void Save(AccountDeletionRecoveryReceipt receipt)
    {
        if (receipt.AccountId <= 0 || string.IsNullOrWhiteSpace(receipt.OperationId)
            || !HasValidRecoveryState(receipt))
        {
            throw new ArgumentException("A deletion recovery entry must have an account, operation and receipt.", nameof(receipt));
        }

        // Add replaces this account/resource entry; never delete a prior receipt before its replacement is protected.
        var vault = new PasswordVault();
        vault.Add(new PasswordCredential(Resource, receipt.AccountId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            JsonSerializer.Serialize(receipt)));

        var saved = Read(receipt.AccountId);

        if (JsonSerializer.Serialize(saved) != JsonSerializer.Serialize(receipt))
        {
            throw new InvalidOperationException("The deletion recovery entry could not be verified.");
        }

        settings.Set(Resource + ".LastAccount", receipt.AccountId);
    }

    public void Remove(int accountId, string operationId)
    {
        var saved = Read(accountId);

        if (saved?.OperationId != operationId)
        {
            return;
        }

        try
        {
            var vault = new PasswordVault();
            vault.Remove(vault.Retrieve(Resource, accountId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            if (LastAccountId == accountId)
            {
                settings.Set(Resource + ".LastAccount", 0);
            }
        }
        catch (COMException exception) when (exception.HResult == ElementNotFound)
        {
        }
    }

    private static bool HasValidRecoveryState(AccountDeletionRecoveryReceipt receipt) =>
        receipt.ConfirmedCompletion
            ? receipt.State == "completed" && receipt.StatusReceipt.Length == 0 && !receipt.AwaitingAdmission
            : receipt.State != "completed" && (!string.IsNullOrWhiteSpace(receipt.StatusReceipt) || receipt.AwaitingAdmission);
}
