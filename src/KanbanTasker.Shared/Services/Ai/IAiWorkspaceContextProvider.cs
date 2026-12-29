using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace KanbanTasker.Shared.Services;

public interface IAiWorkspaceContextProvider
{
    Task<IReadOnlyList<ClientAiWorkspaceContextOption>> GetAvailableContextsAsync(CancellationToken cancellationToken = default);

    Task<ClientAiChatMessage> BuildContextMessageAsync(CancellationToken cancellationToken = default);

    Task<ClientAiChatMessage> BuildContextMessageAsync(ClientAiWorkspaceContextOption context, CancellationToken cancellationToken = default);
}
