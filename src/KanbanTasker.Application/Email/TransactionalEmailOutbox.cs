using System.Net.Mail;
using System.Text.Encodings.Web;
using System.Text.Json;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Email;

public sealed class TransactionalEmailOutbox(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IOptions<EmailOptions> options,
    TimeProvider clock,
    ILogger<TransactionalEmailOutbox> logger) : ITransactionalEmailOutbox
{
    public const string QueuedStatus = "queued";
    public const string SendingStatus = "sending";
    public const string SentStatus = "sent";
    public const string FailedStatus = "failed";

    public async Task EnqueueAsync(
        TransactionalEmailRequest request,
        CancellationToken cancellationToken = default)
    {
        var emailOptions = options.Value;
        if (!emailOptions.Enabled)
        {
            logger.LogDebug(
                "Transactional email skipped because email is disabled. Template={EmailTemplate}",
                request.Template);
            return;
        }

        var recipientEmail = NormalizeEmail(request.RecipientEmail);
        if (recipientEmail.Length == 0)
        {
            logger.LogInformation(
                "Transactional email skipped because no usable recipient email is available. Template={EmailTemplate}",
                request.Template);
            return;
        }

        var now = clock.GetUtcNow();
        var message = BuildMessage(
            request with { CorrelationId = EnsureCorrelationId(request.CorrelationId) },
            recipientEmail,
            emailOptions,
            now);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        db.TransactionalEmailOutboxMessages.Add(message);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task EnqueueOnceAsync(
        TransactionalEmailRequest request,
        CancellationToken cancellationToken = default)
    {
        var normalizedCorrelationId = NormalizeCorrelationId(request.CorrelationId);
        if (normalizedCorrelationId.Length == 0)
        {
            await EnqueueAsync(request, cancellationToken);
            return;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        if (!await AddOnceAsync(db, request with { CorrelationId = normalizedCorrelationId }, cancellationToken)) return;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueTemplateCorrelationConstraint(exception))
        {
            logger.LogInformation("Transactional email skipped because it was already queued concurrently. Template={EmailTemplate}; CorrelationId={CorrelationId}",
                request.Template,
                normalizedCorrelationId);
        }
    }

    public async Task<bool> AddOnceAsync(
        KanbanDbContext db,
        TransactionalEmailRequest request,
        CancellationToken cancellationToken = default)
    {
        var emailOptions = options.Value;
        if (!emailOptions.Enabled)
        {
            logger.LogDebug("Transactional email skipped because email is disabled. Template={EmailTemplate}", request.Template);
            return false;
        }

        var recipientEmail = NormalizeEmail(request.RecipientEmail);
        if (recipientEmail.Length == 0)
        {
            logger.LogInformation("Transactional email skipped because no usable recipient email is available. Template={EmailTemplate}", request.Template);
            return false;
        }

        var correlationId = NormalizeCorrelationId(request.CorrelationId);
        if (correlationId.Length == 0)
        {
            throw new ArgumentException("An idempotent transactional email requires a correlation ID.", nameof(request));
        }

        var templateCode = GetTemplateCode(request.Template);
        var exists = db.TransactionalEmailOutboxMessages.Local.Any(message =>
                message.Template == templateCode && message.CorrelationId == correlationId) ||
            await db.TransactionalEmailOutboxMessages.AsNoTracking().AnyAsync(message =>
                message.Template == templateCode && message.CorrelationId == correlationId, cancellationToken);
        if (exists) return false;

        db.TransactionalEmailOutboxMessages.Add(BuildMessage(
            request with { CorrelationId = correlationId },
            recipientEmail,
            emailOptions,
            clock.GetUtcNow()));
        return true;
    }

    private static TransactionalEmailOutboxMessageEntity BuildMessage(
        TransactionalEmailRequest request,
        string recipientEmail,
        EmailOptions options,
        DateTimeOffset now)
    {
        var templateCode = GetTemplateCode(request.Template);
        var managed = request.UsesManagedCatalog;
        var subject = GetSubject(request.Template, managed);
        var bodyText = GetTextBody(request.Template, options, request.TemplateData, managed);
        var bodyHtml = GetHtmlBody(request.Template, options, request.TemplateData, managed);

        return new TransactionalEmailOutboxMessageEntity
        {
            Template = templateCode,
            Status = QueuedStatus,
            RecipientEmail = recipientEmail,
            RecipientDisplayName = NormalizeDisplayName(request.RecipientDisplayName),
            Subject = subject,
            BodyText = bodyText,
            BodyHtml = bodyHtml,
            UserProfileId = request.UserProfileId,
            CorrelationId = NormalizeCorrelationId(request.CorrelationId),
            MetadataJson = SerializeTemplateData(request.TemplateData),
            NextAttemptAt = now.UtcDateTime,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    private static string GetTemplateCode(TransactionalEmailTemplate template) =>
        template switch
        {
            TransactionalEmailTemplate.AccountCreated => "account_created",
            TransactionalEmailTemplate.AccountDeleted => "account_deleted",
            TransactionalEmailTemplate.SignInMethodLinked => "sign_in_method_linked",
            TransactionalEmailTemplate.SignInMethodUnlinked => "sign_in_method_unlinked",
            TransactionalEmailTemplate.AiCreditsPurchased => "ai_credits_purchased",
            TransactionalEmailTemplate.SubscriptionActivated => "subscription_activated",
            TransactionalEmailTemplate.SubscriptionCancelScheduled => "subscription_cancel_scheduled",
            TransactionalEmailTemplate.UserFeedbackSubmitted => "user_feedback_submitted",
            _ => throw new ArgumentOutOfRangeException(nameof(template), template, "Unknown transactional email template.")
        };

    private static string SubscriptionSubject(bool managed) =>
        managed ? "Your Kanban Tasker Personal plan" : "Your Kanban Tasker subscription";

    private static string CancellationDetails(bool managed) => managed
        ? "After that date, your cloud account falls back to Free Cloud limits unless you subscribe again. You can still view, export, and delete existing cloud data, but paid features such as new attachment uploads, Kora AI, and Microsoft To Do import may be blocked."
        : "After that date, the features and limits available to you may change. Check your account for details.";

    private static string CreditDetails(bool managed) => managed
        ? "Kora AI credits are available for AI features while your account has the required cloud plan access."
        : "You can check your credit balance in your account.";

    private static string GetSubject(TransactionalEmailTemplate template, bool managed) =>
        template switch
        {
            TransactionalEmailTemplate.AccountCreated => "Welcome to Kanban Tasker",
            TransactionalEmailTemplate.AccountDeleted => "Your Kanban Tasker account was deleted",
            TransactionalEmailTemplate.SignInMethodLinked => "New sign-in method linked to your Kanban Tasker account",
            TransactionalEmailTemplate.SignInMethodUnlinked => "Sign-in method removed from your Kanban Tasker account",
            TransactionalEmailTemplate.AiCreditsPurchased => "AI credits added to your Kanban Tasker account",
            TransactionalEmailTemplate.SubscriptionActivated => $"{SubscriptionSubject(managed)} is active",
            TransactionalEmailTemplate.SubscriptionCancelScheduled => $"{SubscriptionSubject(managed)} is scheduled to cancel",
            TransactionalEmailTemplate.UserFeedbackSubmitted => "New Kanban Tasker feedback received",
            _ => throw new ArgumentOutOfRangeException(nameof(template), template, "Unknown transactional email template.")
        };

    private static string GetTextBody(
        TransactionalEmailTemplate template,
        EmailOptions options,
        IReadOnlyDictionary<string, string?>? templateData,
        bool managed) =>
        template switch
        {
            TransactionalEmailTemplate.AccountCreated =>
                $"""
                Welcome to Kanban Tasker.

                Your Kanban Tasker cloud account is ready. You can open the cloud app at {NormalizeUrl(options.CloudAppUrl)} or install the Windows app at {NormalizeUrl(options.WindowsAppUrl)}.

                Privacy policy: {NormalizeUrl(options.PrivacyPolicyUrl)}
                Support: {NormalizeEmailOrFallback(options.SupportEmail, "support@example.invalid")}
                """,
            TransactionalEmailTemplate.AccountDeleted =>
                $"""
                Your Kanban Tasker cloud account was deleted.

                Cloud account deletion has completed. Billing, legal, tax, fraud-prevention, and support records may be retained where required or reasonably necessary.

                If you did not request this deletion, contact {NormalizeEmailOrFallback(options.SupportEmail, "support@example.invalid")}.
                """,
            TransactionalEmailTemplate.SignInMethodLinked =>
                $"""
                A new sign-in method was linked to your Kanban Tasker account.

                Provider: {TextValue(templateData, "providerName", "Sign-in provider")}
                {OptionalTextLine("Linked email: ", templateData, "linkedEmail")}
                Linked at: {TextValue(templateData, "linkedAt", "Unavailable")}

                If this was you, no action is needed.

                If this was not you, sign in to Kanban Tasker, review your sign-in methods, and contact {NormalizeEmailOrFallback(options.SupportEmail, "support@example.invalid")}.
                """,
            TransactionalEmailTemplate.SignInMethodUnlinked =>
                $"""
                A sign-in method was removed from your Kanban Tasker account.

                Provider: {TextValue(templateData, "providerName", "Sign-in provider")}
                {OptionalTextLine("Removed email: ", templateData, "removedEmail")}
                Removed at: {TextValue(templateData, "removedAt", "Unavailable")}

                If this was you, no action is needed.

                If this was not you, sign in with another linked method, review your sign-in methods, and contact {NormalizeEmailOrFallback(options.SupportEmail, "support@example.invalid")}.
                """,
            TransactionalEmailTemplate.AiCreditsPurchased =>
                $"""
                AI credits were added to your Kanban Tasker account.

                Pack: {TextValue(templateData, "packName", "AI credit pack")}
                Credits granted: {TextValue(templateData, "creditsGranted", "0")}
                Date: {TextValue(templateData, "grantedAt", "Unavailable")}
                {OptionalTextLine("Purchased credits balance: ", templateData, "purchasedCreditBalance")}
                {OptionalTextLine("Total credits available: ", templateData, "totalCreditsAvailable")}

                {CreditDetails(managed)}

                If this purchase was unexpected, contact {NormalizeEmailOrFallback(options.SupportEmail, "support@example.invalid")}.
                """,
            TransactionalEmailTemplate.SubscriptionActivated =>
                $"""
                {SubscriptionSubject(managed)} is active.

                Plan: {TextValue(templateData, "planName", managed ? "Personal Monthly" : "Subscription")}
                Managed through: {TextValue(templateData, "providerName", "your billing provider")}
                {OptionalTextLine("Access renews or remains active through: ", templateData, "accessThrough")}

                You can open Kanban Tasker Cloud at {NormalizeUrl(options.CloudAppUrl)}.

                If this subscription was unexpected, contact {NormalizeEmailOrFallback(options.SupportEmail, "support@example.invalid")}.
                """,
            TransactionalEmailTemplate.SubscriptionCancelScheduled =>
                $"""
                {SubscriptionSubject(managed)} is scheduled to cancel.

                Plan: {TextValue(templateData, "planName", managed ? "Personal Monthly" : "Subscription")}
                Managed through: {TextValue(templateData, "providerName", "your billing provider")}
                Cloud access remains active through: {TextValue(templateData, "accessThrough", "the end of the current billing period")}

                {CancellationDetails(managed)}

                If you did not request this change, contact {NormalizeEmailOrFallback(options.SupportEmail, "support@example.invalid")}.
                """,
            TransactionalEmailTemplate.UserFeedbackSubmitted =>
                $"""
                New Kanban Tasker feedback was submitted.

                Feedback ID: {TextValue(templateData, "feedbackId", "Unavailable")}
                Category: {TextValue(templateData, "category", "other")}
                Status: {TextValue(templateData, "status", "new")}
                Submitted at: {TextValue(templateData, "submittedAt", "Unavailable")}
                Can contact: {TextValue(templateData, "canContact", "no")}
                Contact email: {TextValue(templateData, "contactEmail", "Unavailable")}
                Display name: {TextValue(templateData, "displayName", "Unavailable")}
                Client: {TextValue(templateData, "clientKind", "unknown")}
                App version: {TextValue(templateData, "appVersion", "unknown")}
                Page or view: {TextValue(templateData, "pageOrView", "unknown")}
                Plan: {TextValue(templateData, "planCode", "unknown")}

                Message:
                {TextValue(templateData, "message", string.Empty)}
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(template), template, "Unknown transactional email template.")
        };

    private static string GetHtmlBody(
        TransactionalEmailTemplate template,
        EmailOptions options,
        IReadOnlyDictionary<string, string?>? templateData,
        bool managed)
    {
        var cloudAppUrl = HtmlEncoder.Default.Encode(NormalizeUrl(options.CloudAppUrl));
        var windowsAppUrl = HtmlEncoder.Default.Encode(NormalizeUrl(options.WindowsAppUrl));
        var privacyPolicyUrl = HtmlEncoder.Default.Encode(NormalizeUrl(options.PrivacyPolicyUrl));
        var supportEmail = HtmlEncoder.Default.Encode(NormalizeEmailOrFallback(options.SupportEmail, "support@example.invalid"));
        var packName = HtmlEncoder.Default.Encode(TextValue(templateData, "packName", "AI credit pack"));
        var creditsGranted = HtmlEncoder.Default.Encode(TextValue(templateData, "creditsGranted", "0"));
        var grantedAt = HtmlEncoder.Default.Encode(TextValue(templateData, "grantedAt", "Unavailable"));
        var linkedProviderName = HtmlEncoder.Default.Encode(TextValue(templateData, "providerName", "Sign-in provider"));
        var linkedEmail = HtmlEncoder.Default.Encode(TextValue(templateData, "linkedEmail", string.Empty));
        var linkedAt = HtmlEncoder.Default.Encode(TextValue(templateData, "linkedAt", "Unavailable"));
        var removedProviderName = HtmlEncoder.Default.Encode(TextValue(templateData, "providerName", "Sign-in provider"));
        var removedEmail = HtmlEncoder.Default.Encode(TextValue(templateData, "removedEmail", string.Empty));
        var removedAt = HtmlEncoder.Default.Encode(TextValue(templateData, "removedAt", "Unavailable"));
        var purchasedCreditBalance = HtmlEncoder.Default.Encode(TextValue(templateData, "purchasedCreditBalance", string.Empty));
        var totalCreditsAvailable = HtmlEncoder.Default.Encode(TextValue(templateData, "totalCreditsAvailable", string.Empty));
        var planName = HtmlEncoder.Default.Encode(TextValue(templateData, "planName", managed ? "Personal Monthly" : "Subscription"));
        var providerName = HtmlEncoder.Default.Encode(TextValue(templateData, "providerName", "your billing provider"));
        var accessThrough = HtmlEncoder.Default.Encode(TextValue(templateData, "accessThrough", string.Empty));
        var feedbackId = HtmlEncoder.Default.Encode(TextValue(templateData, "feedbackId", "Unavailable"));
        var feedbackCategory = HtmlEncoder.Default.Encode(TextValue(templateData, "category", "other"));
        var feedbackStatus = HtmlEncoder.Default.Encode(TextValue(templateData, "status", "new"));
        var feedbackSubmittedAt = HtmlEncoder.Default.Encode(TextValue(templateData, "submittedAt", "Unavailable"));
        var feedbackCanContact = HtmlEncoder.Default.Encode(TextValue(templateData, "canContact", "no"));
        var feedbackContactEmail = HtmlEncoder.Default.Encode(TextValue(templateData, "contactEmail", "Unavailable"));
        var feedbackDisplayName = HtmlEncoder.Default.Encode(TextValue(templateData, "displayName", "Unavailable"));
        var feedbackClientKind = HtmlEncoder.Default.Encode(TextValue(templateData, "clientKind", "unknown"));
        var feedbackAppVersion = HtmlEncoder.Default.Encode(TextValue(templateData, "appVersion", "unknown"));
        var feedbackPageOrView = HtmlEncoder.Default.Encode(TextValue(templateData, "pageOrView", "unknown"));
        var feedbackPlanCode = HtmlEncoder.Default.Encode(TextValue(templateData, "planCode", "unknown"));
        var feedbackMessage = HtmlEncoder.Default.Encode(TextValue(templateData, "message", string.Empty));
        var accessThroughHtml = accessThrough.Length == 0
            ? string.Empty
            : $"""
              <li><strong>Access renews or remains active through:</strong> {accessThrough}</li>
              """;
        var purchasedCreditBalanceHtml = purchasedCreditBalance.Length == 0
            ? string.Empty
            : $"""
              <li><strong>Purchased credits balance:</strong> {purchasedCreditBalance}</li>
              """;
        var totalCreditsAvailableHtml = totalCreditsAvailable.Length == 0
            ? string.Empty
            : $"""
              <li><strong>Total credits available:</strong> {totalCreditsAvailable}</li>
              """;
        var linkedEmailHtml = linkedEmail.Length == 0
            ? string.Empty
            : $"""
              <li><strong>Linked email:</strong> {linkedEmail}</li>
              """;
        var removedEmailHtml = removedEmail.Length == 0
            ? string.Empty
            : $"""
              <li><strong>Removed email:</strong> {removedEmail}</li>
              """;

        return template switch
        {
            TransactionalEmailTemplate.AccountCreated =>
                $"""
                <p>Welcome to Kanban Tasker.</p>
                <p>Your Kanban Tasker cloud account is ready.</p>
                <p>
                  <a href="{cloudAppUrl}">Open Kanban Tasker Cloud</a><br>
                  <a href="{windowsAppUrl}">Install the Windows app</a><br>
                  <a href="{privacyPolicyUrl}">Privacy policy</a>
                </p>
                <p>Support: <a href="mailto:{supportEmail}">{supportEmail}</a></p>
                """,
            TransactionalEmailTemplate.AccountDeleted =>
                $"""
                <p>Your Kanban Tasker cloud account was deleted.</p>
                <p>Cloud account deletion has completed. Billing, legal, tax, fraud-prevention, and support records may be retained where required or reasonably necessary.</p>
                <p>If you did not request this deletion, contact <a href="mailto:{supportEmail}">{supportEmail}</a>.</p>
                """,
            TransactionalEmailTemplate.SignInMethodLinked =>
                $"""
                <p>A new sign-in method was linked to your Kanban Tasker account.</p>
                <ul>
                  <li><strong>Provider:</strong> {linkedProviderName}</li>
                  {linkedEmailHtml}
                  <li><strong>Linked at:</strong> {linkedAt}</li>
                </ul>
                <p>If this was you, no action is needed.</p>
                <p>If this was not you, sign in to Kanban Tasker, review your sign-in methods, and contact <a href="mailto:{supportEmail}">{supportEmail}</a>.</p>
                """,
            TransactionalEmailTemplate.SignInMethodUnlinked =>
                $"""
                <p>A sign-in method was removed from your Kanban Tasker account.</p>
                <ul>
                  <li><strong>Provider:</strong> {removedProviderName}</li>
                  {removedEmailHtml}
                  <li><strong>Removed at:</strong> {removedAt}</li>
                </ul>
                <p>If this was you, no action is needed.</p>
                <p>If this was not you, sign in with another linked method, review your sign-in methods, and contact <a href="mailto:{supportEmail}">{supportEmail}</a>.</p>
                """,
            TransactionalEmailTemplate.AiCreditsPurchased =>
                $"""
                <p>AI credits were added to your Kanban Tasker account.</p>
                <ul>
                  <li><strong>Pack:</strong> {packName}</li>
                  <li><strong>Credits granted:</strong> {creditsGranted}</li>
                  <li><strong>Date:</strong> {grantedAt}</li>
                  {purchasedCreditBalanceHtml}
                  {totalCreditsAvailableHtml}
                </ul>
                <p>{CreditDetails(managed)}</p>
                <p>If this purchase was unexpected, contact <a href="mailto:{supportEmail}">{supportEmail}</a>.</p>
                """,
            TransactionalEmailTemplate.SubscriptionActivated =>
                $"""
                <p>{SubscriptionSubject(managed)} is active.</p>
                <ul>
                  <li><strong>Plan:</strong> {planName}</li>
                  <li><strong>Managed through:</strong> {providerName}</li>
                  {accessThroughHtml}
                </ul>
                <p><a href="{cloudAppUrl}">Open Kanban Tasker Cloud</a></p>
                <p>If this subscription was unexpected, contact <a href="mailto:{supportEmail}">{supportEmail}</a>.</p>
                """,
            TransactionalEmailTemplate.SubscriptionCancelScheduled =>
                $"""
                <p>{SubscriptionSubject(managed)} is scheduled to cancel.</p>
                <ul>
                  <li><strong>Plan:</strong> {planName}</li>
                  <li><strong>Managed through:</strong> {providerName}</li>
                  <li><strong>Cloud access remains active through:</strong> {HtmlEncoder.Default.Encode(TextValue(templateData, "accessThrough", "the end of the current billing period"))}</li>
                </ul>
                <p>{CancellationDetails(managed)}</p>
                <p>If you did not request this change, contact <a href="mailto:{supportEmail}">{supportEmail}</a>.</p>
                """,
            TransactionalEmailTemplate.UserFeedbackSubmitted =>
                $"""
                <p>New Kanban Tasker feedback was submitted.</p>
                <ul>
                  <li><strong>Feedback ID:</strong> {feedbackId}</li>
                  <li><strong>Category:</strong> {feedbackCategory}</li>
                  <li><strong>Status:</strong> {feedbackStatus}</li>
                  <li><strong>Submitted at:</strong> {feedbackSubmittedAt}</li>
                  <li><strong>Can contact:</strong> {feedbackCanContact}</li>
                  <li><strong>Contact email:</strong> {feedbackContactEmail}</li>
                  <li><strong>Display name:</strong> {feedbackDisplayName}</li>
                  <li><strong>Client:</strong> {feedbackClientKind}</li>
                  <li><strong>App version:</strong> {feedbackAppVersion}</li>
                  <li><strong>Page or view:</strong> {feedbackPageOrView}</li>
                  <li><strong>Plan:</strong> {feedbackPlanCode}</li>
                </ul>
                <p><strong>Message</strong></p>
                <p style="white-space: pre-wrap;">{feedbackMessage}</p>
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(template), template, "Unknown transactional email template.")
        };
    }

    private static string TextValue(IReadOnlyDictionary<string, string?>? values, string key, string fallback)
    {
        if (values is null || !values.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return value.Trim();
    }

    private static string OptionalTextLine(string label, IReadOnlyDictionary<string, string?>? values, string key)
    {
        var value = TextValue(values, key, string.Empty);
        return value.Length == 0 ? string.Empty : $"{label}{value}";
    }

    private static string SerializeTemplateData(IReadOnlyDictionary<string, string?>? values)
    {
        if (values is null || values.Count == 0)
        {
            return "{}";
        }

        var json = JsonSerializer.Serialize(values);
        return json.Length > 4000 ? "{}" : json;
    }

    private static string NormalizeEmail(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        value = value.Trim();
        if (value.Length > 320)
        {
            return string.Empty;
        }

        try
        {
            var address = new MailAddress(value);
            return string.Equals(address.Address, value, StringComparison.OrdinalIgnoreCase)
                ? address.Address
                : string.Empty;
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }

    private static string NormalizeEmailOrFallback(string value, string fallback)
    {
        var normalized = NormalizeEmail(value);
        return normalized.Length == 0 ? fallback : normalized;
    }

    private static string NormalizeDisplayName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        value = value.Trim();
        return value.Length > 220 ? value[..220] : value;
    }

    private static string NormalizeCorrelationId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        value = value.Trim();
        return value.Length > 120 ? value[..120] : value;
    }

    private static string EnsureCorrelationId(string? value)
    {
        var normalized = NormalizeCorrelationId(value);
        return normalized.Length == 0 ? $"email:{Guid.NewGuid():N}" : normalized;
    }

    private static bool IsUniqueTemplateCorrelationConstraint(DbUpdateException exception)
    {
        var message = exception.InnerException?.Message ?? exception.Message;
        return message.Contains("IX_TransactionalEmailOutboxMessages_Template_CorrelationId", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("UNIQUE constraint failed: TransactionalEmailOutboxMessages.Template, TransactionalEmailOutboxMessages.CorrelationId", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("duplicate", StringComparison.OrdinalIgnoreCase) && message.Contains("Template", StringComparison.OrdinalIgnoreCase) && message.Contains("CorrelationId", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeUrl(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "https://example.invalid";
        }

        value = value.Trim();
        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
            ? uri.ToString()
            : "https://example.invalid";
    }
}
