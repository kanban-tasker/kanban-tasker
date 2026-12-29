using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class AiAssistantViewModel
{
    private const string UnconfirmedExchangeMessage = "This request's outcome is not confirmed. Use Check request status; do not resend the same request.";
    private readonly AiExchangeRecoveryStore _exchangeRecovery;
    private string _exchangeRecoveryMessage = string.Empty;

    public IAsyncRelayCommand CheckExchangeCommand { get; private set; } = null!;
    public string ExchangeRecoveryMessage => _exchangeRecoveryMessage;
    public bool HasExchangeRecovery => CurrentExchangeRecovery() is not null;
    public bool ShowExchangeRecovery => HasExchangeRecovery && !IsBusy;
    private bool HasUnresolvedExchange => CurrentExchangeRecovery() is { Terminal: false };

    private void InitializeExchangeRecovery()
    {
        CheckExchangeCommand = new AsyncRelayCommand(CheckExchangeAsync, () => !IsBusy && HasExchangeRecovery);
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(IsBusy))
            {
                CheckExchangeCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(ShowExchangeRecovery));
            }
        };
    }

    private AiExchangeRecoveryEntry? CurrentExchangeRecovery()
    {
        var owner = CaptureRequestOwner();
        return owner.Cloud && owner.Account.AccountId is { } accountId
            && _workspaceSelectionService.CurrentWorkspaceId is { } workspace && SelectedConversationId is { } conversation
            ? _exchangeRecovery.Find(accountId, workspace, conversation) : null;
    }

    private void NotifyExchangeRecovery(string? message = null)
    {
        _exchangeRecoveryMessage = message ?? (HasExchangeRecovery
            ? "The reply hasn't been confirmed yet. Check its status before sending again."
            : string.Empty);
        OnPropertyChanged(nameof(HasExchangeRecovery));
        OnPropertyChanged(nameof(ShowExchangeRecovery));
        OnPropertyChanged(nameof(ExchangeRecoveryMessage));
        CheckExchangeCommand?.NotifyCanExecuteChanged();
        RefreshInputCommands();
    }

    private async Task<bool> TrySendIncrementalAsync(AiConversationSummaryDto conversation, string content,
        string clientMessageId, int? boardId, IReadOnlyList<AiConversationContextMessageDto> context,
        CancellationToken cancellationToken, KoraRequestOwner owner)
    {
        if (!owner.Cloud) return false;
        if (_conversationStore is not IClientAiExchangeStore exchanges)
            throw new InvalidOperationException("Cloud Kora requires bounded exchanges.");
        var supportsExchanges = await exchanges.SupportsExchangesAsync(cancellationToken, owner.Account);
        VerifyRequestOwner(owner);
        if (!supportsExchanges) throw new InvalidOperationException("Cloud Kora requires bounded exchanges.");
        var workspaceId = owner.WorkspaceId
            ?? throw new InvalidOperationException("Select a cloud workspace before sending.");
        var entry = new AiExchangeRecoveryEntry(owner.Account.AccountId!.Value, workspaceId, conversation.Id,
            clientMessageId, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddSeconds(30));
        _exchangeRecovery.Save(entry);
        NotifyExchangeRecovery();
        AiConversationExchangeResultDto response;
        try
        {
            response = await exchanges.SendExchangeAsync(conversation.Id, new()
            {
                Content = content, ClientMessageId = clientMessageId, BoardId = boardId,
                ContextMessages = context
            }, cancellationToken, owner.Account);
        }
        catch (KanbanApiException exception) when (AiRegionUnavailableException.IsRegionalRejection(exception))
        {
            VerifyExchangeOwner(owner, entry);
            _exchangeRecovery.Remove(entry);
            NotifyExchangeRecovery();
            throw new AiRegionUnavailableException(exception.Code);
        }
        VerifyExchangeOwner(owner, entry);
        await CompleteIncrementalExchangeAsync(response, entry, exchanges, owner, cancellationToken, applyActions: true);
        return true;
    }

    private async Task CheckExchangeAsync()
    {
        var entry = CurrentExchangeRecovery();
        if (entry is null || _conversationStore is not IClientAiExchangeStore exchanges) return;
        var owner = CaptureRequestOwner();
        if (entry.NextCheckAt > DateTimeOffset.UtcNow)
        {
            NotifyExchangeRecovery($"Wait {Math.Ceiling((entry.NextCheckAt - DateTimeOffset.UtcNow).TotalSeconds)} seconds before checking again.");
            return;
        }

        IsBusy = true;
        try
        {
            VerifyExchangeOwner(owner, entry);
            // Persist the cooldown before I/O so restart or an unavailable dependency cannot create a retry loop.
            entry = entry with { NextCheckAt = DateTimeOffset.UtcNow.AddSeconds(30) };
            _exchangeRecovery.Save(entry);
            var status = await exchanges.GetExchangeStatusAsync(entry.ConversationId, entry.ClientMessageId,
                CancellationToken.None, owner.Account);
            VerifyExchangeOwner(owner, entry);
            if (status.State == "completed" && status.Result is { } result)
            {
                // Recovery presents pending actions for explicit application; it never repeats an uncertain model/tool call.
                await CompleteIncrementalExchangeAsync(result, entry, exchanges, owner, CancellationToken.None, applyActions: false);
                return;
            }

            var terminal = status.State is "execution_unknown" or "reconciliation_required" or "failed";
            var wait = Math.Clamp(status.RetryAfterSeconds ?? 30, 30, 3600);
            _exchangeRecovery.Save(entry with { Terminal = terminal, NextCheckAt = DateTimeOffset.UtcNow.AddSeconds(wait) });
            NotifyExchangeRecovery(terminal
                ? "This request needs attention. Kora will not repeat its model or tools automatically. Check the conversation and your board before starting a new request."
                : "Kora is still completing this request. You can check again later; no new request was submitted.");
        }
        catch (Exception) when (!IsRequestOwnerCurrent(owner)) { }
        catch (KanbanApiException exception) when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            VerifyExchangeOwner(owner, entry);
            _exchangeRecovery.Save(entry with { Terminal = true });
            NotifyExchangeRecovery("No accessible saved result was found. Nothing was resubmitted. Check the conversation and board before starting a new request.");
        }
        catch (Exception exception)
        {
            if (entry.WorkspaceId == _workspaceSelectionService.CurrentWorkspaceId && entry.ConversationId == SelectedConversationId)
            {
                if (exception is KanbanApiException { RetryAfter: { } retryAfter } && retryAfter > TimeSpan.FromSeconds(30))
                    _exchangeRecovery.Save(entry with { NextCheckAt = DateTimeOffset.UtcNow.Add(retryAfter) });
                NotifyExchangeRecovery($"The saved request could not be checked. {FormatFriendlyError(exception)} No request was repeated.");
            }
        }
        finally { IsBusy = false; }
    }

    private void VerifyExchangeOwner(KoraRequestOwner owner, AiExchangeRecoveryEntry entry)
    {
        VerifyRequestOwner(owner);
        if (_workspaceSelectionService.CurrentWorkspaceId != entry.WorkspaceId || SelectedConversationId != entry.ConversationId)
            throw new OperationCanceledException("The Kora conversation changed.");
    }

    private async Task CompleteIncrementalExchangeAsync(AiConversationExchangeResultDto result,
        AiExchangeRecoveryEntry entry, IClientAiExchangeStore exchanges, KoraRequestOwner owner,
        CancellationToken cancellationToken, bool applyActions)
    {
        VerifyExchangeOwner(owner, entry);
        ValidateExchange(result, entry);
        PublishExchange(result, entry, owner);
        if (applyActions)
        {
            var actions = result.AssistantMessage.Actions.Where(action => action.Status == "pending").ToArray();
            foreach (var action in actions)
            {
                VerifyExchangeOwner(owner, entry);
                var applied = await _conversationStore.ExecuteActionAsync(entry.ConversationId, action.Id,
                    cancellationToken, owner.Account, WorkspaceDataMode.Cloud);
                VerifyExchangeOwner(owner, entry);
                if (applied.Result.Success && GetActionTaskId(action) is var taskId && taskId > 0)
                    NotifyTaskChanged(action.Name, taskId);
            }

            if (actions.Length > 0)
            {
                var refreshed = await exchanges.GetExchangeStatusAsync(entry.ConversationId, entry.ClientMessageId,
                    cancellationToken, owner.Account);
                VerifyExchangeOwner(owner, entry);
                if (refreshed.Result is not { } updated)
                    throw new InvalidOperationException("The reply is saved, but action status needs another check.");
                ValidateExchange(updated, entry);
                PublishExchange(updated, entry, owner);
            }
        }

        VerifyExchangeOwner(owner, entry);
        _exchangeRecovery.Remove(entry);
        NotifyExchangeRecovery();
        Status = "Assistant replied.";
        ResetQuoteForNextPrompt();
        // The reply is already confirmed. These bounded reads reconcile list cursors/counts;
        // a read failure must never turn that success into an uncertain or repeated send.
        await ReconcileCompletedExchangeHistoryAsync(owner, entry.ConversationId);
    }

    private bool _isRefreshingCompletedExchange;

    private async Task ReconcileCompletedExchangeHistoryAsync(KoraRequestOwner owner, long conversationId)
    {
        _isRefreshingCompletedExchange = true;
        OnPropertyChanged(nameof(IsConversationPageLoading));
        try
        {
            await RefreshConversationsAsync();
            if (!IsRequestOwnerCurrent(owner) || SelectedConversationId != conversationId) return;
            await RefreshMessagesAsync();
        }
        catch (Exception) when (!IsRequestOwnerCurrent(owner)) { }
        catch (Exception exception)
        {
            if (SelectedConversationId == conversationId)
                ShowInteractionNotice($"Your reply is saved, but history could not be refreshed. {FormatFriendlyError(exception)}");
        }
        finally
        {
            _isRefreshingCompletedExchange = false;
            OnPropertyChanged(nameof(IsConversationPageLoading));
        }
    }

    private static void ValidateExchange(AiConversationExchangeResultDto result, AiExchangeRecoveryEntry entry)
    {
        if (result.Conversation.Id != entry.ConversationId || result.Conversation.WorkspaceId != entry.WorkspaceId
            || result.UserMessage.ConversationId != entry.ConversationId || result.AssistantMessage.ConversationId != entry.ConversationId
            || result.UserMessage.ClientMessageId != entry.ClientMessageId)
            throw new InvalidOperationException("The saved response does not belong to this Kora request.");
    }

    private void PublishExchange(AiConversationExchangeResultDto result, AiExchangeRecoveryEntry entry, KoraRequestOwner owner)
    {
        CommitRequest(owner, () =>
        {
            VerifyExchangeOwner(owner, entry);
            UpsertConversation(result.Conversation, owner);
            SelectedConversation = result.Conversation;
            VerifyExchangeOwner(owner, entry);
            ReconcileMessageResults([result.UserMessage, result.AssistantMessage], removeMissing: false);
            RememberExchangeMessages(result, owner);
            SetPendingActions(result.AssistantMessage.Actions.Where(action => action.Status == "pending").ToArray());
            RequestScrollToBottom(disableAnimation: false);
        });
    }
}
