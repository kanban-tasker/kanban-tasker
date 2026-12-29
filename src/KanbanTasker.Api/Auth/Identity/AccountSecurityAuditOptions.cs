namespace KanbanTasker.Api.Auth;

public sealed class AccountSecurityAuditOptions
{
    public bool Enabled { get; set; } = true;
    public string HashKey { get; set; } = string.Empty;
}
