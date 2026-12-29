using System.Threading.Tasks;

namespace KanbanTasker.Shared.Services;

public interface ILocalOpenAiCredentialService
{
    bool HasApiKey();
    Task<string?> GetApiKeyAsync();
    Task SaveApiKeyAsync(string apiKey);
    Task ClearApiKeyAsync();
}

