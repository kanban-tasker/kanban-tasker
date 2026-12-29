using System.Threading.Tasks;

namespace KanbanTasker.Shared.Services;

public interface IGraphAuthService
{
    Task<string> GetAccessTokenAsync(params string[] scopes);
    Task<string> SignInInteractiveAsync(string[] scopes, bool selectAccount = true);
    Task<string?> TryGetAccessTokenSilentAsync(params string[] scopes);
    Task<string?> GetSignedInAccountAsync(params string[] scopes);
    Task SignOutAsync();
}
