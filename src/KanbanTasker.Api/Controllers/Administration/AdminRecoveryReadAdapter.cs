using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.Application.Admin;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.DataProtection;

namespace KanbanTasker.Api.Controllers;

/// <summary>Additive recovery pages have protected, operator/query-bound cursors; legacy admin contracts stay unchanged.</summary>
public sealed partial class AdminRecoveryReadAdapter(
    AdminObservabilityService service,
    IAdminObservabilityRepository auditRepository,
    IAdminAuditContext actor,
    IDataProtectionProvider protection)
{
    private readonly ITimeLimitedDataProtector protector = protection
        .CreateProtector("KanbanTasker.Admin.RecoveryCursor.v1").ToTimeLimitedDataProtector();

    public static bool Handles(string kind) => kind is "email-outbox" or "billing-inbox" or "ai-accounting" or "export-artifacts";

    public async Task<AdminReadPageDto<AdminOperationDto>> ReadAsync(string kind, AdminReadFilter filter, CancellationToken cancellationToken)
    {
        var binding = Binding(kind, filter);
        var originalCursor = filter.Cursor;
        try
        {
            if (originalCursor is not null)
            {
                try { filter.Cursor = Unprotect(originalCursor, binding); }
                catch (ArgumentException)
                {
                    await auditRepository.RecordAsync("operations.list", null, null, "invalid-request", cancellationToken);
                    throw;
                }
            }

            var page = await service.OperationsAsync(kind, filter, cancellationToken);
            return page with { NextCursor = page.NextCursor is null ? null : protector.Protect(
                JsonSerializer.Serialize(new Cursor(binding, page.NextCursor)), TimeSpan.FromMinutes(15)) };
        }
        finally
        {
            filter.Cursor = originalCursor;
        }
    }

    private string Unprotect(string encoded, string binding)
    {
        try
        {
            if (encoded.Length > 2048) throw new FormatException();
            var cursor = JsonSerializer.Deserialize<Cursor>(protector.Unprotect(encoded));
            if (cursor is null || cursor.Binding != binding || cursor.Position is null || cursor.Position.Length > 512) throw new FormatException();
            return cursor.Position;
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or JsonException)
        {
            throw new ArgumentException("Invalid or expired recovery cursor.");
        }
    }

    private string Binding(string kind, AdminReadFilter filter)
    {
        var current = actor.Current ?? throw new InvalidOperationException("Admin identity is required.");
        var normalized = JsonSerializer.Serialize(new
        {
            current.TenantId, current.ObjectId, Kind = kind, filter.PageSize,
            From = filter.From?.ToUniversalTime(), To = filter.To?.ToUniversalTime(),
            filter.Status, filter.UserProfileId, filter.RecordId, filter.AttentionOnly
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    private sealed record Cursor(string Binding, string Position);
}
