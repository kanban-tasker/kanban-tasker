namespace KanbanTasker.Api.Auth;

public sealed class IdentityReauthorizationException(string code, string safeMessage) : Exception(safeMessage)
{
    public string Code { get; } = code;
    public string SafeMessage { get; } = safeMessage;
}
