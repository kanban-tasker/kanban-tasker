using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.Application.Admin;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.DataProtection;

namespace KanbanTasker.Api.Controllers;

public sealed partial class AdminRecoveryReadAdapter
{
    public async Task<AdminReadPageDto<AdminTagCatalogStateDto>> TagCatalogAsync(
        AdminTagCatalogFilter filter, CancellationToken cancellationToken)
    {
        AdminTagCatalogFilter normalized;
        string binding;
        try
        {
            normalized = AdminTagCatalogQuery.Normalize(filter);
            var current = actor.Current ?? throw new InvalidOperationException("Admin identity is required.");
            binding = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                current.TenantId, current.ObjectId, Kind = "tag-catalog", normalized.PageSize,
                normalized.WorkspaceId, normalized.Status, normalized.AttentionOnly
            }))));
            if (normalized.Cursor is not null) normalized.Cursor = Unprotect(normalized.Cursor, binding);
        }
        catch (ArgumentException)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await auditRepository.RecordAsync("operations.tag-catalog", null, null, "invalid-request", timeout.Token);
            throw;
        }

        var page = await service.TagCatalogAsync(normalized, cancellationToken);
        return page with
        {
            NextCursor = page.NextCursor is null ? null : protector.Protect(
                JsonSerializer.Serialize(new Cursor(binding, page.NextCursor)), TimeSpan.FromMinutes(15))
        };
    }
}
