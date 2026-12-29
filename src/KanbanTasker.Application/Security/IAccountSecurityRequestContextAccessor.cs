namespace KanbanTasker.Application.Security;

public interface IAccountSecurityRequestContextAccessor
{
    AccountSecurityRequestContext Capture(string? clientKind = null, string? deviceName = null);
}
