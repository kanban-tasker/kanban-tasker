namespace KanbanTasker.Shared.Dto;

public class AppAnnouncementDto
{
    public long Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string Severity { get; set; } = string.Empty;
    public string Placement { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public bool Dismissible { get; set; }
    public string? ActionText { get; set; }
    public string? ActionUrl { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
}

public sealed class AppAnnouncementAdminDto : AppAnnouncementDto
{
    public DateTimeOffset? ArchivedAt { get; set; }
    public int? CreatedByUserProfileId { get; set; }
}

public sealed class CreateAppAnnouncementRequestDto
{
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string Severity { get; set; } = "info";
    public string Placement { get; set; } = "banner";
    public string Audience { get; set; } = "all";
    public DateTimeOffset? StartsAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public bool Dismissible { get; set; } = true;
    public string? ActionText { get; set; }
    public string? ActionUrl { get; set; }
}

public sealed class UpdateAppAnnouncementRequestDto
{
    public string? Title { get; set; }
    public string? Body { get; set; }
    public string? Severity { get; set; }
    public string? Placement { get; set; }
    public string? Audience { get; set; }
    public DateTimeOffset? StartsAt { get; set; }
    private DateTimeOffset? _EndsAt;
    [System.Text.Json.Serialization.JsonIgnore] public bool HasEndsAt { get; private set; }
    public DateTimeOffset? EndsAt { get => _EndsAt; set { _EndsAt = value; HasEndsAt = true; } }
    public bool? Dismissible { get; set; }
    private string? _ActionText;
    [System.Text.Json.Serialization.JsonIgnore] public bool HasActionText { get; private set; }
    public string? ActionText { get => _ActionText; set { _ActionText = value; HasActionText = true; } }
    private string? _ActionUrl;
    [System.Text.Json.Serialization.JsonIgnore] public bool HasActionUrl { get; private set; }
    public string? ActionUrl { get => _ActionUrl; set { _ActionUrl = value; HasActionUrl = true; } }
}
