using System.Globalization;
using System.Text.Json;
using KanbanTasker.Api.Billing;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Email;
using KanbanTasker.Application.Workers;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.BillingEvents;

public sealed partial class BillingProductEventProcessor(
    KanbanDbContext dbContext,
    IBillingGateway billingGateway,
    ITransactionalEmailOutbox transactionalEmailOutbox,
    ILogger<BillingProductEventProcessor> logger,
    IOptions<BillingOptions> billingOptions,
    IWorkerShutdown? shutdown = null)
{
    private const int SupportedSchemaVersion = 1;
    private readonly BillingOptions _options = billingOptions.Value;

    public async Task<BillingProductEventResponse> ProcessAsync(
        BillingProductEventEnvelope envelope,
        CancellationToken cancellationToken)
    {
        var validationError = ValidateEnvelope(envelope);
        if (validationError is not null)
        {
            return new BillingProductEventResponse("rejected", validationError);
        }

        if (!int.TryParse(envelope.AccountId, NumberStyles.None, CultureInfo.InvariantCulture, out var userProfileId) || userProfileId <= 0)
        {
            return new BillingProductEventResponse("rejected", "Billing account id is not a Kanban user profile id.");
        }

        dbContext.Database.SetCommandTimeout(5);
        BillingProductEventInboxEntity incoming;
        try
        {
            incoming = BillingProductEventIdentity.Create(envelope);
        }
        catch (JsonException)
        {
            return new BillingProductEventResponse("rejected", "Billing event payload is invalid or exceeds its bound.");
        }
        var inbox = incoming;
        dbContext.BillingProductEventInboxMessages.Add(inbox);
        BillingCacheGenerationEntity? invalidation = null;
        try
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            inbox.CreatedAt = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(dbContext, cancellationToken));
            if (await ProfileMutationLock.AcquireAsync(dbContext, userProfileId, cancellationToken))
            {
                invalidation = await BillingCacheGenerationWrites.StageAsync(dbContext, userProfileId, cancellationToken);
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraint(exception))
        {
            // The failed inbox insertion rolled back its generation change too.
            // Do not let tracked state from that transaction leak into retry effects.
            if (invalidation is not null) dbContext.Entry(invalidation).State = EntityState.Detached;
            dbContext.Entry(inbox).State = EntityState.Detached;
            inbox = await dbContext.BillingProductEventInboxMessages
                .FirstOrDefaultAsync(
                    message => message.EventId == incoming.EventId || message.IdempotencyKey == incoming.IdempotencyKey,
                    cancellationToken)
                ?? throw new InvalidOperationException("Billing product event inbox row was not found after unique constraint.");

            if (!BillingProductEventIdentity.Matches(inbox, incoming))
            {
                return new BillingProductEventResponse("rejected", "Billing event identity was already accepted with different content.");
            }

            if (string.Equals(inbox.Status, "processed", StringComparison.OrdinalIgnoreCase))
            {
                logger.LogInformation(
                    "Duplicate Billing product event ignored. EventId={EventId}; IdempotencyKey={IdempotencyKey}; EventType={EventType}",
                    envelope.EventId,
                    envelope.IdempotencyKey,
                    envelope.EventType);
                return new BillingProductEventResponse("duplicate");
            }

        }

        if (billingGateway is RemoteBillingGateway remoteBillingGateway)
        {
            remoteBillingGateway.ClearCachedAccount(inbox.AccountId);
        }

        var recordedId = inbox.Id;
        dbContext.Entry(inbox).State = EntityState.Detached;
        return await ProcessRecordedAsync(recordedId, cancellationToken);
    }

    private async Task EnqueueEmailAsync(
        UserProfileEntity user,
        BillingProductEventEnvelope envelope,
        CancellationToken cancellationToken)
    {
        var recipientEmail = GetRecipientEmail(user);
        var displayName = string.IsNullOrWhiteSpace(user.BillingDisplayName) ? user.DisplayName : user.BillingDisplayName;

        var request = envelope.EventType switch
        {
            "ai_credits.granted" => new TransactionalEmailRequest(
                TransactionalEmailTemplate.AiCreditsPurchased,
                recipientEmail,
                displayName,
                user.Id,
                NormalizeCorrelationId(GetCreditCorrelationId(envelope)),
                new Dictionary<string, string?>
                {
                    ["packName"] = GetPayloadString(envelope, "packName") ?? CreditPackName(envelope),
                    ["creditsGranted"] = FormatNumber(GetPayloadInt(envelope, "creditsGranted")),
                    ["grantedAt"] = FormatEmailDate(GetPayloadDate(envelope, "grantCreatedAt") ?? envelope.OccurredAt),
                    ["purchasedCreditBalance"] = FormatNullableNumber(GetPayloadInt(envelope, "purchasedCreditsRemaining")),
                    ["totalCreditsAvailable"] = FormatNullableNumber(GetPayloadInt(envelope, "totalCreditsAvailable"))
                }),
            "subscription.activated" => new TransactionalEmailRequest(
                TransactionalEmailTemplate.SubscriptionActivated,
                recipientEmail,
                displayName,
                user.Id,
                NormalizeCorrelationId(GetSubscriptionActivatedCorrelationId(envelope)),
                new Dictionary<string, string?>
                {
                    ["planName"] = PlanDisplayName(GetPayloadString(envelope, "planCode")),
                    ["providerName"] = ProviderDisplayName(envelope.Source.Provider),
                    ["accessThrough"] = FormatNullableEmailDate(GetPayloadDate(envelope, "currentPeriodEnd"))
                }),
            "subscription.cancel_scheduled" => new TransactionalEmailRequest(
                TransactionalEmailTemplate.SubscriptionCancelScheduled,
                recipientEmail,
                displayName,
                user.Id,
                NormalizeCorrelationId(GetSubscriptionCancelCorrelationId(envelope)),
                new Dictionary<string, string?>
                {
                    ["planName"] = PlanDisplayName(GetPayloadString(envelope, "planCode")),
                    ["providerName"] = ProviderDisplayName(envelope.Source.Provider),
                    ["accessThrough"] = FormatNullableEmailDate(GetPayloadDate(envelope, "currentPeriodEnd"))
                }),
            _ => throw new InvalidOperationException($"Unsupported Billing product event type '{envelope.EventType}'.")
        };

        await transactionalEmailOutbox.AddOnceAsync(
            dbContext, request with { UsesManagedCatalog = _options.Catalog is not null }, cancellationToken);
    }

    private string? ValidateEnvelope(BillingProductEventEnvelope envelope)
    {
        if (envelope.SchemaVersion != SupportedSchemaVersion)
        {
            return "Unsupported Billing event schema version.";
        }

        if (string.IsNullOrEmpty(_options.BoundProduct) || !string.Equals(envelope.ProductCode, _options.BoundProduct, StringComparison.Ordinal))
        {
            return "Billing event product code is not accepted by this service.";
        }

        if (string.IsNullOrWhiteSpace(envelope.EventId) ||
            string.IsNullOrWhiteSpace(envelope.IdempotencyKey) ||
            string.IsNullOrWhiteSpace(envelope.AccountId) ||
            envelope.Source is null ||
            string.IsNullOrWhiteSpace(envelope.Source.Provider) ||
            string.IsNullOrWhiteSpace(envelope.Source.ResourceType) ||
            string.IsNullOrWhiteSpace(envelope.Source.ResourceId))
        {
            return "Billing event is missing required fields.";
        }

        if (envelope.EventId.Trim().Length > 80 || envelope.IdempotencyKey.Trim().Length > 300 ||
            envelope.AccountId.Length > 256 || envelope.Source.Provider.Trim().Length > 80 ||
            envelope.Source.ResourceType.Trim().Length > 120 || envelope.Source.ResourceId.Trim().Length > 300 ||
            envelope.Payload is null)
        {
            return "Billing event fields exceed their supported bounds.";
        }

        return envelope.EventType is "ai_credits.granted" or
            "subscription.activated" or
            "subscription.cancel_scheduled" or
            "plan_access.changed"
            ? null
            : "Billing event type is not supported.";
    }

    private static bool IsUniqueConstraint(DbUpdateException exception)
    {
        var message = exception.InnerException?.Message ?? exception.Message;
        return message.Contains("duplicate", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("unique constraint", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetRecipientEmail(UserProfileEntity user) =>
        string.IsNullOrWhiteSpace(user.BillingEmail) ? user.Email : user.BillingEmail;

    private static string GetCreditCorrelationId(BillingProductEventEnvelope envelope)
    {
        if (envelope.Source.Provider.Equals("stripe", StringComparison.OrdinalIgnoreCase) &&
            envelope.Source.ResourceType.Equals("checkout_session", StringComparison.OrdinalIgnoreCase))
        {
            return $"checkout:stripe:{envelope.Source.ResourceId}";
        }

        if (envelope.Source.Provider.Equals("apple", StringComparison.OrdinalIgnoreCase))
        {
            return $"apple:{envelope.Source.ResourceId}";
        }

        return envelope.IdempotencyKey;
    }

    private static string GetSubscriptionActivatedCorrelationId(BillingProductEventEnvelope envelope)
    {
        if (envelope.Source.Provider.Equals("stripe", StringComparison.OrdinalIgnoreCase) &&
            envelope.Source.ResourceType.Equals("checkout_session", StringComparison.OrdinalIgnoreCase))
        {
            return $"subscription_activated:stripe:{envelope.Source.ResourceId}";
        }

        return $"subscription_activated:{envelope.Source.Provider}:{envelope.Source.ResourceId}";
    }

    private static string GetSubscriptionCancelCorrelationId(BillingProductEventEnvelope envelope)
    {
        var periodEnd = GetPayloadDate(envelope, "currentPeriodEnd")?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? envelope.OccurredAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        var planCode = GetPayloadString(envelope, "planCode") ?? "unknown";
        return $"subscription_cancel_scheduled:{envelope.AccountId}:{envelope.Source.Provider}:{planCode}:{periodEnd}";
    }

    private static string NormalizeCorrelationId(string value)
    {
        value = string.IsNullOrWhiteSpace(value) ? $"billing-event:{Guid.NewGuid():N}" : value.Trim();
        return value.Length <= 120 ? value : value[..120];
    }

    private string CreditPackName(BillingProductEventEnvelope envelope)
    {
        var planCode = _options.Catalog is null ? null : GetPayloadString(envelope, "planCode");
        return planCode switch
        {
            "ai_credits_500" => "500 AI credits",
            "ai_credits_1500" => "1,500 AI credits",
            _ => $"{FormatNumber(GetPayloadInt(envelope, "creditsGranted"))} AI credits"
        };
    }

    private string PlanDisplayName(string? planCode) =>
        _options.Catalog is null ? BillingManagementState.IndependentPlanLabel(planCode) : planCode switch
        {
            "personal_monthly" => "Personal Monthly",
            "pro_monthly" => "Pro Monthly",
            "free" => "Free Cloud",
            null or "" => "Personal Monthly",
            _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(planCode.Replace('_', ' '))
        };

    private static string ProviderDisplayName(string? provider) =>
        provider?.ToLowerInvariant() switch
        {
            "apple" => "Apple App Store",
            "stripe" => "Stripe",
            "paypal" => "PayPal",
            null or "" => "your billing provider",
            _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(provider.Replace('_', ' '))
        };

    private static string FormatNumber(int? value) =>
        (value ?? 0).ToString("N0", CultureInfo.InvariantCulture);

    private static string? FormatNullableNumber(int? value) =>
        value is null ? null : value.Value.ToString("N0", CultureInfo.InvariantCulture);

    private static string FormatEmailDate(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("MMM d, yyyy 'at' h:mm tt 'UTC'", CultureInfo.InvariantCulture);

    private static string? FormatNullableEmailDate(DateTimeOffset? value) =>
        value is null ? null : FormatEmailDate(value.Value);

    private static string? GetPayloadString(BillingProductEventEnvelope envelope, string key)
    {
        if (!envelope.Payload.TryGetValue(key, out var value) || value is null)
        {
            return null;
        }

        return value switch
        {
            string text when !string.IsNullOrWhiteSpace(text) => text.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            JsonElement { ValueKind: JsonValueKind.Number } element => element.GetRawText(),
            _ => value.ToString()
        };
    }

    private static int? GetPayloadInt(BillingProductEventEnvelope envelope, string key)
    {
        if (!envelope.Payload.TryGetValue(key, out var value) || value is null)
        {
            return null;
        }

        return value switch
        {
            int number => number,
            long number when number is >= int.MinValue and <= int.MaxValue => (int)number,
            double number => checked((int)Math.Floor(number)),
            decimal number => checked((int)Math.Floor(number)),
            JsonElement { ValueKind: JsonValueKind.Number } element when element.TryGetInt32(out var number) => number,
            JsonElement { ValueKind: JsonValueKind.String } element when int.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number,
            string text when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number,
            _ => null
        };
    }

    private static DateTimeOffset? GetPayloadDate(BillingProductEventEnvelope envelope, string key)
    {
        var value = GetPayloadString(envelope, key);
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;
    }
}
