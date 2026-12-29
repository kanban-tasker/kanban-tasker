namespace KanbanTasker.Application.Security;

public sealed class EmptyAccountSecurityRequestContextAccessor : IAccountSecurityRequestContextAccessor
{
    public AccountSecurityRequestContext Capture(string? clientKind = null, string? deviceName = null) =>
        AccountSecurityRequestContext.Empty with
        {
            ClientKind = clientKind?.Trim() ?? string.Empty,
            DeviceName = deviceName?.Trim() ?? string.Empty
        };
}
