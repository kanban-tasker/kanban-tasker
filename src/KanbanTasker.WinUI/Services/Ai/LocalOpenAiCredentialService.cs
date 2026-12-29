using KanbanTasker.Shared.Services;
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Security.Credentials;

namespace KanbanTasker.WinUI.Services.Ai;

public sealed class LocalOpenAiCredentialService : ILocalOpenAiCredentialService
{
    private const int ElementNotFoundHResult = unchecked((int)0x80070490);
    private const string ResourceName = "KanbanTaskerCommunity.LocalOpenAI";
    private const string UserName = "OpenAI";

    public bool HasApiKey() => TryFindCredential(new PasswordVault(), out _);

    public Task<string?> GetApiKeyAsync()
    {
        try
        {
            var vault = new PasswordVault();
            if (!TryFindCredential(vault, out var savedCredential))
            {
                return Task.FromResult<string?>(null);
            }

            var credential = vault.Retrieve(savedCredential.Resource, savedCredential.UserName);
            credential.RetrievePassword();
            return Task.FromResult<string?>(credential.Password);
        }
        catch (COMException ex) when (IsElementNotFound(ex))
        {
            return Task.FromResult<string?>(null);
        }
    }

    public Task SaveApiKeyAsync(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ArgumentException("OpenAI API key cannot be empty.", nameof(apiKey));
        }

        var vault = new PasswordVault();
        RemoveStoredCredentials(vault);
        vault.Add(new PasswordCredential(ResourceName, UserName, apiKey.Trim()));
        return Task.CompletedTask;
    }

    public Task ClearApiKeyAsync()
    {
        RemoveStoredCredentials(new PasswordVault());
        return Task.CompletedTask;
    }

    private static bool TryFindCredential(PasswordVault vault, out PasswordCredential credential)
    {
        try
        {
            credential = vault.RetrieveAll()
                .FirstOrDefault(item => item.Resource == ResourceName && item.UserName == UserName)!;
            return credential != null;
        }
        catch (COMException ex) when (IsElementNotFound(ex))
        {
            credential = null!;
            return false;
        }
    }

    private static void RemoveStoredCredentials(PasswordVault vault)
    {
        while (TryFindCredential(vault, out var credential))
        {
            vault.Remove(credential);
        }
    }

    private static bool IsElementNotFound(COMException ex) => ex.HResult == ElementNotFoundHResult;
}
