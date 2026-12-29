using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Application.Ai;

/// <summary>Durable direct-chat accounting. Recovery never starts a provider or tool call.</summary>
public sealed class AiDirectChatService(
    IAiDirectChatRepository repository,
    IAiAccountingPersistence accounting,
    IAiAssistantService assistant,
    IBillingFeatureGate features,
    IDurableBillingUsageGate billing,
    IAiDirectResponseProtector protector,
    AiAccountingRecoveryProcessor recovery,
    Region.IAiRegionalPolicy regionalPolicy) : IAiDirectChatService
{
    public async Task<AiChatResponse> SendAsync(WorkspaceSession session, AiChatRequest request,
        string requestIdentity, CancellationToken cancellationToken)
    {
        var identity = IdentityHash(requestIdentity);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Messages is null || request.Messages.Any(message => message is null || message.Role is null || message.Content is null))
            throw new ArgumentException("AI messages must contain a role and content.", nameof(request));
        int? boardId = null;
        if (!string.IsNullOrWhiteSpace(request.BoardId))
        {
            if (!int.TryParse(request.BoardId, out var parsed) || parsed < 1)
                throw new ArgumentException("The AI board identifier is invalid.", nameof(request));
            boardId = parsed;
        }
        request = request with { WorkspaceId = session.WorkspaceId.ToString() };
        var requestHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));
        await AuthorizeAsync(session, cancellationToken);
        var existing = await repository.FindAsync(session.UserProfileId, session.WorkspaceId, identity, cancellationToken);
        if (existing is not null) return await ResumeAsync(session, identity, requestHash, existing, cancellationToken);

        regionalPolicy.EnsureNewWorkAllowed();

        // A new accepted operation needs a new financial identity after the 30-day receipt window.
        // The winning acceptance persists this entire prepared request before any external call.
        var prepared = billing.PrepareReservation(session.UserProfileId.ToString(), request,
            $"ai-direct:v1:{session.UserProfileId}:{Guid.NewGuid():N}");
        var token = "v1:" + Guid.NewGuid().ToString("N");
        var acceptance = await AcceptAuthorizedAsync(new(session.UserProfileId, session.WorkspaceId, identity,
            requestHash, token, AiAccountingRecoveryProcessor.Write(prepared, 16000), boardId), cancellationToken);
        if (!acceptance.Accepted)
            return await ResumeAsync(session, identity, requestHash, acceptance.Receipt, cancellationToken);

        var operationId = acceptance.Receipt.AccountingOperationId;
        var responsePersisted = false;
        var reservationEstablished = false;
        await using var lease = new AiAccountingLease(accounting, operationId, token, cancellationToken);
        try
        {
            var reservation = await billing.ReservePreparedAsync(prepared, lease.Token);
            reservationEstablished = true;
            await repository.ProviderStartingAsync(operationId, token,
                AiAccountingRecoveryProcessor.Write(reservation, 4000), lease.Token);
            var response = await assistant.ChatAsync(request, lease.Token);
            var commit = billing.PrepareCommit(reservation, response, billing.CalculateCharge(reservation, response.Usage));
            var responseJson = AiAccountingRecoveryProcessor.Write(response, 2_000_000);
            var encrypted = protector.Protect(session.UserProfileId, session.WorkspaceId, identity, responseJson);
            await repository.PersistResponseAsync(operationId, token, encrypted,
                AiAccountingRecoveryProcessor.Write(commit, 16000), TimeSpan.FromHours(24), lease.Token);
            responsePersisted = true;
            await recovery.ReconcileOwnedAsync(operationId, token, lease.Token);
            return response;
        }
        catch (Exception exception)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var rejected = !reservationEstablished && exception is IBillingReservationFailure { ReservationDefinitelyRejected: true };
            try
            {
                if (rejected) await recovery.RejectReservationOwnedAsync(operationId, token, cleanup.Token);
                else await recovery.ReconcileOwnedAsync(operationId, token, cleanup.Token);
            }
            catch { await recovery.DeferOwnedAsync(operationId, token); }
            if (exception is OperationCanceledException) throw;
            throw new AiConversationConflictException(rejected ? "ai_request_rejected" : responsePersisted ? "ai_request_in_progress" : "ai_execution_unknown",
                rejected ? "The credit reservation was rejected before AI execution."
                    : responsePersisted ? "The reply is saved and accounting is awaiting recovery. Check this request's status."
                    : "Execution was interrupted. Check this request's status and the workspace; do not repeat it with a new identity automatically.", exception);
        }
    }

    public async Task<AiDirectChatStatus> GetStatusAsync(WorkspaceSession session, string requestIdentity, CancellationToken cancellationToken)
    {
        var identity = IdentityHash(requestIdentity);
        await AuthorizeAsync(session, cancellationToken);
        var receipt = await repository.FindAsync(session.UserProfileId, session.WorkspaceId, identity, cancellationToken)
            ?? throw new WorkspaceException(WorkspaceException.NotFound, "The AI request was not found.");
        return ReadStatus(session, identity, receipt);
    }

    private async Task<AiChatResponse> ResumeAsync(WorkspaceSession session, string identity, string hash,
        DirectChatReceipt receipt, CancellationToken cancellationToken)
    {
        if (receipt.RequestHash != hash)
            throw new AiConversationConflictException("ai_request_conflict", "This request identity was used for different content.");
        if (receipt.Status is "response_persisted" or "commit_pending")
        {
            await recovery.TryRecoverAsync(receipt.AccountingOperationId, cancellationToken);
            receipt = await repository.FindAsync(session.UserProfileId, session.WorkspaceId, identity, cancellationToken)
                ?? throw new WorkspaceException(WorkspaceException.NotFound, "The AI request was not found.");
        }
        var status = ReadStatus(session, identity, receipt);
        if (status.Result is { } response) return response;
        throw new AiConversationConflictException(status.State == "rejected" ? "ai_request_rejected"
                : status.State == "processing" ? "ai_request_in_progress" : "ai_execution_unknown",
            status.State == "processing" ? "This request is awaiting recovery. Check its status; do not submit a new identity."
                : "This request cannot be replayed. Check the workspace before starting a new request.");
    }

    private AiDirectChatStatus ReadStatus(WorkspaceSession session, string identity, DirectChatReceipt receipt)
    {
        if (receipt.Status == "completed")
        {
            if (receipt.ResponseExpired || string.IsNullOrEmpty(receipt.ProtectedResponse)) return new("result_expired");
            var json = protector.Unprotect(session.UserProfileId, session.WorkspaceId, identity, receipt.ProtectedResponse);
            return new("completed", AiAccountingRecoveryProcessor.Read<AiChatResponse>(json, 2_000_000));
        }
        return receipt.Status switch
        {
            "released" when receipt.FailureCode == "ai_reservation_rejected" => new("rejected"),
            "rejected" => new("rejected"),
            "released" or "execution_unknown" => new("execution_unknown"),
            "reconciliation_required" => new("reconciliation_required"),
            _ => new("processing", RetryAfterSeconds: 30)
        };
    }

    private async Task AuthorizeAsync(WorkspaceSession session, CancellationToken cancellationToken)
    {
        await features.EnsureWorkspaceAccessAllowedAsync(session.UserProfileId.ToString(), cancellationToken);
        await features.EnsureAiAssistantAllowedAsync(session.UserProfileId.ToString(), cancellationToken);
    }

    private async Task<DirectChatAcceptance> AcceptAuthorizedAsync(DirectChatAcceptanceRequest request, CancellationToken cancellationToken)
    {
        try { return await repository.AcceptAsync(request, cancellationToken); }
        catch (UnauthorizedAccessException)
        {
            throw new WorkspaceException(WorkspaceException.NotFound, "The AI workspace or board is not available.");
        }
    }

    public static string IdentityHash(string identity)
    {
        if (string.IsNullOrWhiteSpace(identity) || identity.Length > 128
            || identity.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.')))
            throw new ArgumentException("An AI request identity must contain 1–128 ASCII letters, digits, dots, underscores or hyphens.", nameof(identity));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }
}
