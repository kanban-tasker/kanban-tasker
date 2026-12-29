using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.DataMode;

public sealed partial class RemoteBoardReadService(
    KanbanApiClient apiClient,
    IWorkspaceContext workspaceContext,
    IBackendSessionService? backendSession = null,
    IApiAccessTokenProvider? tokenProvider = null,
    TimeProvider? timeProvider = null) : IBoardReadService, IClientBoardPageReader, IClientBoardTaskSession, IClientTaskHistoryPageReader, IClientBoardDestinationSession
{
    private const string CloudUnavailableMessage = "Kanban Tasker could not reach the cloud service. Check your connection and try again.";
    private const string CloudTimeoutMessage = "Kanban Tasker cloud did not respond in time. Check your connection and try again.";

    public async Task<IReadOnlyList<BoardDto>> GetBoardsAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null) =>
        await ExecuteCloudBoardReadAsync(async () =>
        {
            void Verify()
            {
                if (account is null)
                {
                    return;
                }

                if (backendSession is null || account.AccountId is not int id)
                {
                    throw new OperationCanceledException("The cloud account changed.");
                }

                backendSession.CommitAccountState(id, account.AuthenticationGeneration, () => { });
            }
            Verify();

            var workspaceId = RequireWorkspaceId();
            var token = account is null || tokenProvider is null ? null : await tokenProvider.GetAccessTokenAsync(cancellationToken);
            Verify();

            if (account is not null && string.IsNullOrWhiteSpace(token))
            {
                throw new UnauthorizedAccessException("Sign in to load boards.");
            }

            var result = await apiClient.GetBoardsAsync(workspaceId, cancellationToken, token);
            Verify();

            return result;
        });

    public async Task<IReadOnlyList<ColumnDto>> GetColumnsAsync(int boardId, CancellationToken cancellationToken = default) =>
        await ExecuteCloudBoardReadAsync(async () =>
            await apiClient.GetColumnsAsync(RequireWorkspaceId(), boardId, cancellationToken));

    public async Task<IReadOnlyList<TaskDto>> SearchTasksAsync(TaskSearchOptions options, CancellationToken cancellationToken = default) =>
        await ExecuteCloudBoardReadAsync(async () =>
            await apiClient.GetTasksAsync(RequireWorkspaceId(), options, cancellationToken));

    public async Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(CancellationToken cancellationToken = default) =>
        await ExecuteCloudBoardReadAsync(async () =>
            await apiClient.GetTagsAsync(RequireWorkspaceId(), cancellationToken));

    private int RequireWorkspaceId()
    {
        if (workspaceContext.CurrentWorkspaceId is int workspaceId && workspaceId > 0)
        {
            return workspaceId;
        }

        throw new CloudSessionRefreshUnavailableException(
            "Your cloud workspace is still loading. Wait a moment and try again.");
    }

    private static async Task<T> ExecuteCloudBoardReadAsync<T>(Func<Task<T>> load)
    {
        try
        {
            return await load();
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new CloudWorkspaceSignInRequiredException(
                "Sign in to use your cloud workspace.",
                ex);
        }
        catch (KanbanApiException ex) when (CloudEnvironmentAccessDeniedException.Matches(ex))
        {
            throw new CloudEnvironmentAccessDeniedException(ex);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.PaymentRequired && ex.BillingState == "unavailable")
        {
            throw new CloudSessionRefreshUnavailableException(
                "Cloud access could not be checked right now. Please wait a moment, then try again.", ex);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new CloudSessionRefreshUnavailableException(
                "Too many requests. Please wait a moment, then refresh and try again.", ex);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.PaymentRequired)
        {
            throw new CloudWorkspaceAccessRequiredException(ex.Message, ex);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            throw new CloudSessionRefreshUnavailableException(CloudUnavailableMessage, ex);
        }
        catch (KanbanApiUnavailableException ex)
        {
            throw new CloudSessionRefreshUnavailableException(CloudUnavailableMessage, ex);
        }
        catch (TimeoutException ex)
        {
            throw new CloudSessionRefreshUnavailableException(CloudTimeoutMessage, ex);
        }
    }
}
