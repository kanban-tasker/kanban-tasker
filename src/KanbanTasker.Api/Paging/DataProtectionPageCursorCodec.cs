using System.Security.Cryptography;
using System.Text.Json;
using KanbanTasker.Application.Paging;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.AspNetCore.DataProtection;

namespace KanbanTasker.Api.Paging;

public sealed class DataProtectionPageCursorCodec(IDataProtectionProvider provider) : IPageCursorCodec
{
    private readonly ITimeLimitedDataProtector _protector = provider
        // Discard pre-tombstone cursors: previously deleted scopes cannot be reconstructed safely.
        .CreateProtector("KanbanTasker.Paging.Cursor", "v2")
        .ToTimeLimitedDataProtector();

    public string Protect(PageCursorState state) =>
        _protector.Protect(JsonSerializer.Serialize(state), TimeSpan.FromMinutes(15));

    public PageCursorState Unprotect(string cursor)
    {
        try
        {
            if (cursor.Length is 0 or > 4096)
            {
                throw InvalidCursor();
            }

            var state = JsonSerializer.Deserialize<PageCursorState>(_protector.Unprotect(cursor));
            return state is { Binding.Length: 64, Position.Id: > 0, Version.Length: > 0 and <= 128 }
                ? state
                : throw InvalidCursor();
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException or FormatException)
        {
            throw InvalidCursor();
        }
    }

    private static CollectionPageException InvalidCursor() =>
        new("paging_cursor_invalid", "The page cursor is invalid or expired. Refresh this collection.");
}
