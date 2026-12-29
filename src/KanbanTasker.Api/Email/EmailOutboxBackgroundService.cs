using System.Net;
using System.Text;
using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Email;
using KanbanTasker.Application.Feedback;
using KanbanTasker.Application.Workers;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Email;

public sealed partial class EmailOutboxBackgroundService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    ITransactionalEmailSender emailSender,
    IOptions<EmailOptions> options,
    ILogger<EmailOutboxBackgroundService> logger,
    IEmailOutboxRepository outboxRepository,
    IAttachmentStorage? attachmentStorage = null,
    IOptions<FeedbackOptions>? feedbackOptions = null,
    IWorkerShutdown? shutdown = null) : BackgroundService
{
    private const int MaxLastErrorMessageLength = 1000;
    private const int LeaseSeconds = 120;
    private readonly SemaphoreSlim _processing = new(1, 1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, shutdown?.StoppingToken ?? default);
        stoppingToken = stopping.Token;
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = GetPollInterval(options.Value);
            var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                if (options.Value.Enabled)
                {
                    await ProcessDueMessagesAsync(shutdown?.ProcessingToken ?? stoppingToken);
                }
                SafeTelemetry.RecordWorker("email-outbox", "success", System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                SafeTelemetry.RecordWorker("email-outbox", "transient_failure", System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
                logger.LogError("Transactional email outbox worker tick failed. ErrorType={ErrorType}", ex.GetType().Name);
            }

            await Task.Delay(delay, stoppingToken);
        }
    }

    public async Task<int> ProcessDueMessagesAsync(CancellationToken cancellationToken = default)
    {
        if (!await _processing.WaitAsync(0, cancellationToken)) return 0;
        try
        {
            return await ProcessBatchAsync(cancellationToken);
        }
        finally
        {
            _processing.Release();
        }
    }

    private async Task<int> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        using var claims = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown?.StoppingToken ?? default);
        var emailOptions = options.Value;
        var batchSize = Math.Clamp(emailOptions.Outbox.BatchSize <= 0 ? 20 : emailOptions.Outbox.BatchSize, 1, 250);
        var candidates = await outboxRepository.FindDueAsync(batchSize, claims.Token);

        var processed = 0;
        foreach (var messageId in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (claims.IsCancellationRequested) break;
            var message = await outboxRepository.TryClaimAsync(messageId, LeaseSeconds,
                EmailDeliveryRetryPolicy.MaximumAutomaticRetryAge, claims.Token);
            if (message == null)
            {
                continue;
            }

            await ProcessWithOwnershipAsync(message, cancellationToken);
            processed++;
        }

        return processed;
    }

    private async Task ProcessClaimedMessageAsync(
        TransactionalEmailOutboxMessageEntity message,
        CancellationToken cancellationToken)
    {
        try
        {
            var enriched = await EnrichFeedbackMessageAsync(message, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await emailSender.SendAsync(enriched, cancellationToken);
            if (!await outboxRepository.CompleteAsync(message.Id, message.LockedBy, cancellationToken))
            {
                logger.LogWarning("Email completion lost ownership. EmailOutboxMessageId={EmailOutboxMessageId}", message.Id);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Transactional email send failed. EmailOutboxMessageId={EmailOutboxMessageId}; Template={EmailTemplate}; AttemptCount={AttemptCount}; ErrorType={ErrorType}",
                message.Id,
                message.Template,
                message.AttemptCount + 1,
                ex.GetType().Name);
            await MarkFailedOrRetryAsync(message, ex, cancellationToken);
        }
    }

    private async Task<TransactionalEmailOutboxMessageEntity> EnrichFeedbackMessageAsync(
        TransactionalEmailOutboxMessageEntity message,
        CancellationToken cancellationToken)
    {
        const string prefix = "user_feedback_submitted:";
        if (attachmentStorage == null || feedbackOptions == null ||
            !message.Template.Equals("user_feedback_submitted", StringComparison.Ordinal) ||
            !message.CorrelationId.StartsWith(prefix, StringComparison.Ordinal) ||
            !long.TryParse(message.CorrelationId[prefix.Length..], out var feedbackId))
        {
            return message;
        }

        var now = DateTimeOffset.UtcNow;
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var attachmentCandidates = await db.UserFeedbackAttachments.AsNoTracking()
            .Where(item => item.FeedbackId == feedbackId && item.UploadState == "ready" && item.ExpiredAt == null)
            .OrderBy(item => item.DisplayOrder)
            .ToListAsync(cancellationToken);
        // SQLite cannot translate DateTimeOffset ordering. Retention filtering in memory keeps
        // feedback-email enrichment behavior identical across all supported database providers.
        var attachments = attachmentCandidates
            .Where(item => item.RetentionExpiresAt > now)
            .ToList();
        if (attachments.Count == 0)
        {
            return message;
        }

        var expiresAt = now.AddHours(Math.Clamp(feedbackOptions.Value.Screenshots.EmailSasHours, 1, 24 * 14));
        var text = new StringBuilder(message.BodyText).AppendLine().AppendLine().AppendLine("Screenshots:");
        var html = new StringBuilder(message.BodyHtml).Append("<hr><p><strong>Screenshots</strong></p><ol>");
        foreach (var attachment in attachments)
        {
            var link = await attachmentStorage.CreateDownloadLinkAsync(attachment.BlobName, expiresAt, cancellationToken);
            text.Append(attachment.DisplayOrder).Append(". ").Append(attachment.FileName).Append(": ").AppendLine(link.Uri.ToString());
            html.Append("<li><a href=\"").Append(WebUtility.HtmlEncode(link.Uri.ToString())).Append("\">")
                .Append(WebUtility.HtmlEncode(attachment.FileName)).Append("</a></li>");
        }
        text.AppendLine().Append("Links expire ").Append(expiresAt.ToString("u")).AppendLine(". Forwarding this email grants access until expiry.");
        html.Append("</ol><p>Links expire ").Append(WebUtility.HtmlEncode(expiresAt.ToString("u")))
            .Append(". Forwarding this email grants access until expiry.</p>");

        return CloneWithBodies(message, text.ToString(), html.ToString());
    }

    private static TransactionalEmailOutboxMessageEntity CloneWithBodies(
        TransactionalEmailOutboxMessageEntity source,
        string bodyText,
        string bodyHtml) => new()
    {
        Id = source.Id, Template = source.Template, Status = source.Status,
        RecipientEmail = source.RecipientEmail, RecipientDisplayName = source.RecipientDisplayName,
        Subject = source.Subject, BodyText = bodyText, BodyHtml = bodyHtml,
        UserProfileId = source.UserProfileId, CorrelationId = source.CorrelationId,
        MetadataJson = source.MetadataJson, AttemptCount = source.AttemptCount,
        NextAttemptAt = source.NextAttemptAt, LockedUntil = source.LockedUntil,
        LockedBy = source.LockedBy, LastErrorCode = source.LastErrorCode,
        LastErrorMessage = source.LastErrorMessage, CreatedAt = source.CreatedAt,
        UpdatedAt = source.UpdatedAt, SentAt = source.SentAt, FailedAt = source.FailedAt
    };

    private async Task MarkFailedOrRetryAsync(
        TransactionalEmailOutboxMessageEntity message,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var maxAttempts = Math.Clamp(options.Value.Outbox.MaxAttempts <= 0 ? 5 : options.Value.Outbox.MaxAttempts, 1, 100);
        var attemptCount = message.AttemptCount + 1;
        var failure = new EmailOutboxFailure(attemptCount, attemptCount >= maxAttempts,
            (int)GetBackoff(attemptCount).TotalSeconds, NormalizeErrorCode(exception), NormalizeErrorMessage(exception.Message));
        if (!await outboxRepository.FailAsync(message.Id, message.LockedBy, failure, cancellationToken))
        {
            logger.LogWarning("Email failure update lost ownership. EmailOutboxMessageId={EmailOutboxMessageId}", message.Id);
        }
    }

    private static TimeSpan GetPollInterval(EmailOptions options) =>
        TimeSpan.FromSeconds(Math.Clamp(options.Outbox.PollIntervalSeconds <= 0 ? 30 : options.Outbox.PollIntervalSeconds, 5, 3600));

    private static TimeSpan GetBackoff(int attemptCount)
    {
        var exponent = Math.Clamp(attemptCount - 1, 0, 8);
        var minutes = Math.Min(Math.Pow(2, exponent), 60);
        return TimeSpan.FromMinutes(minutes);
    }

    private static string NormalizeErrorCode(Exception exception) =>
        exception.GetType().Name.Length > 120
            ? exception.GetType().Name[..120]
            : exception.GetType().Name;

    private static string NormalizeErrorMessage(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return string.Empty;
        }

        message = message
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();
        return message.Length > MaxLastErrorMessageLength ? message[..MaxLastErrorMessageLength] : message;
    }
}
