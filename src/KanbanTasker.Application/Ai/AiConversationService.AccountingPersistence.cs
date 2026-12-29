using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Application.Ai;

public sealed partial class AiConversationService
{
    private Task PersistReplyAsync(long operationId, string token, WorkspaceSession session, string content,
        int? boardId, BillingUsageReservation reservation, AiChatResponse response, CancellationToken cancellationToken)
    {
        var charge = billingUsageGate.CalculateCharge(reservation, response.Usage);
        var commit = billingUsageGate.PrepareCommit(reservation, response, charge);
        var assistant = new AiAccountingAssistant(response.AssistantMessage, response.Usage?.Model ?? string.Empty,
            response.Usage?.InputTokens, response.Usage?.CachedInputTokens, response.Usage?.CacheWriteTokens,
            response.Usage?.OutputTokens, response.Usage?.TotalTokens,
            reservation.EstimatedQuantity > 0 ? reservation.EstimatedQuantity : null,
            reservation.IsEnabled ? reservation.ReservationId : string.Empty,
            response.PendingActions.Select(action => new AiAccountingAction(action.Name, action.Description,
                action.Arguments.GetRawText())).ToList());
        var reply = new AiAccountingReplyWrite(session.UserProfileId, session.WorkspaceId, content, CreateTitle(content),
            boardId, assistant, charge.Credits, charge.PricingPolicyVersion, charge.UsedFallback,
            AiAccountingRecoveryProcessor.Write(commit, 16000));
        return accounting.PersistReplyAsync(operationId, token, reply, cancellationToken);
    }
}
