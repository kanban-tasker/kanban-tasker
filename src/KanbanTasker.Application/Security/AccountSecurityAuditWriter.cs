using System.Text.Json;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Application.Security;

public sealed class AccountSecurityAuditWriter(IDbContextFactory<KanbanDbContext> dbContextFactory) : IAccountSecurityAuditWriter
{
    public void Add(KanbanDbContext db, AccountSecurityAuditEvent auditEvent)
    {
        db.AccountSecurityEvents.Add(ToEntity(auditEvent));
    }

    public async Task RecordAsync(AccountSecurityAuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        Add(db, auditEvent);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static AccountSecurityEventEntity ToEntity(AccountSecurityAuditEvent auditEvent)
    {
        return new AccountSecurityEventEntity
        {
            UserProfileId = auditEvent.UserProfileId,
            EventType = Trim(auditEvent.EventType, 100),
            Result = Trim(auditEvent.Result, 40),
            Provider = Trim(auditEvent.Provider, 40),
            ProviderEmail = auditEvent.ProviderEmailVerified ? Trim(auditEvent.ProviderEmail, 320) : string.Empty,
            ProviderEmailVerified = auditEvent.ProviderEmailVerified,
            UserIdentityId = auditEvent.UserIdentityId,
            OccurredAt = auditEvent.OccurredAt,
            ClientKind = Trim(auditEvent.RequestContext.ClientKind, 40),
            DeviceName = Trim(auditEvent.RequestContext.DeviceName, 160),
            IpAddressHash = Trim(auditEvent.RequestContext.IpAddressHash, 128),
            UserAgentHash = Trim(auditEvent.RequestContext.UserAgentHash, 128),
            CorrelationId = Trim(auditEvent.CorrelationId, 160),
            MetadataJson = SerializeBoundedMetadata(auditEvent.Metadata)
        };
    }

    private static string SerializeBoundedMetadata(IReadOnlyDictionary<string, string?> metadata)
    {
        if (metadata.Count == 0)
        {
            return "{}";
        }

        var bounded = metadata
            .Where(item => !string.IsNullOrWhiteSpace(item.Key))
            .Select(item => new KeyValuePair<string, string?>(
                Trim(item.Key, 80),
                item.Value is null ? null : Trim(item.Value, 500)))
            .GroupBy(item => item.Key, StringComparer.Ordinal)
            .Select(group => group.First())
            .Take(50)
            .ToDictionary(
                item => item.Key,
                item => item.Value,
                StringComparer.Ordinal);

        var serialized = JsonSerializer.Serialize(bounded);
        if (serialized.Length <= 4000)
        {
            return serialized;
        }

        return JsonSerializer.Serialize(new Dictionary<string, string?>
        {
            ["truncated"] = "true"
        });
    }

    private static string Trim(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        return trimmed[..Math.Min(trimmed.Length, maxLength)];
    }
}
