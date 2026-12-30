namespace KanbanTasker.Api.MicrosoftTodo;

public sealed class MicrosoftTodoOAuthOptions
{
    public string Instance { get; set; } = "https://login.microsoftonline.com/";
    public string TenantId { get; set; } = "common";
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string CallbackUrl { get; set; } = string.Empty;
    public string[] AllowedReturnUrls { get; set; } =
    [
        "http://localhost:5173/microsoft-todo",
        "http://localhost:5174/microsoft-todo",
        "http://localhost:5175/microsoft-todo",
        "https://localhost:5173/microsoft-todo",
        PackageDefaults.Scheme + "://microsoft-todo",
        PackageDefaults.Scheme + "://microsoft-todo/connect"
    ];
    public string[] AllowedReturnUrlPrefixes { get; set; } = [];
}
