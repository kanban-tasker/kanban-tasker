namespace KanbanTasker.Shared.Dto;

public sealed class MicrosoftTodoStatusDto
{
    public bool IsAvailable { get; set; }
    public bool RequiresMicrosoftSignIn { get; set; }
    public bool IsConnected { get; set; }
    /// <summary>The caller owns a stored connection that can be disconnected, even if credentials require reconnecting.</summary>
    public bool CanDisconnect { get; set; }
    public string AccountName { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public DateTimeOffset? ConnectedAt { get; set; }
    public DateTimeOffset? LastRefreshAt { get; set; }
}
