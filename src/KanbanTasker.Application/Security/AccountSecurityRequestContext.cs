namespace KanbanTasker.Application.Security;

public sealed record AccountSecurityRequestContext(
    string ClientKind,
    string DeviceName,
    string IpAddressHash,
    string UserAgentHash)
{
    public static AccountSecurityRequestContext Empty { get; } = new(
        string.Empty,
        string.Empty,
        string.Empty,
        string.Empty);
}
