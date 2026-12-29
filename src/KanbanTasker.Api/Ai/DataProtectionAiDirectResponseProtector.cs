using KanbanTasker.Application.Ai;
using Microsoft.AspNetCore.DataProtection;

namespace KanbanTasker.Api.AI;

public sealed class DataProtectionAiDirectResponseProtector(IDataProtectionProvider provider) : IAiDirectResponseProtector
{
    public string Protect(int accountId, int workspaceId, string identityHash, string response) =>
        ForReceipt(accountId, workspaceId, identityHash).Protect(response);

    public string Unprotect(int accountId, int workspaceId, string identityHash, string protectedResponse) =>
        ForReceipt(accountId, workspaceId, identityHash).Unprotect(protectedResponse);

    private IDataProtector ForReceipt(int accountId, int workspaceId, string identityHash) =>
        provider.CreateProtector("KanbanTasker.Ai.DirectChat.Response", "v1", accountId.ToString(), workspaceId.ToString(), identityHash);
}
