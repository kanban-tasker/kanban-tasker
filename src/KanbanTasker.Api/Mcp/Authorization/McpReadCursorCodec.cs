using System.Security.Cryptography;
using System.Text.Json;
using KanbanTasker.Application.DelegatedAccess;
using Microsoft.AspNetCore.DataProtection;

namespace KanbanTasker.Api.Mcp.Authorization;

public sealed class McpReadCursorCodec(IDataProtectionProvider provider) : IDelegatedReadCursorCodec
{
    private readonly ITimeLimitedDataProtector protector = provider
        .CreateProtector("KanbanTasker.Mcp.ReadCursor", "v1")
        .ToTimeLimitedDataProtector();

    public string Protect(DelegatedReadCursor cursor)
        => protector.Protect(JsonSerializer.Serialize(cursor), TimeSpan.FromMinutes(10));

    public DelegatedReadCursor Unprotect(string cursor)
    {
        if (cursor.Length is 0 or > 4096)
        {
            throw new DelegatedRequestException();
        }

        try
        {
            return JsonSerializer.Deserialize<DelegatedReadCursor>(protector.Unprotect(cursor))
                ?? throw new DelegatedRequestException();
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException or FormatException)
        {
            throw new DelegatedRequestException();
        }
    }
}
