using System;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.ViewModels;

public sealed class AiChatMessageItem(string role, string content) : Observable
{
    private string _role = role;
    private string _content = content;
    private long? _conversationMessageId;
    private DateTimeOffset? _createdAt;
    private int? _chargedCredits;
    private string? _model;

    public AiChatMessageItem(AiConversationMessageDto message)
        : this(message.Role, message.Content)
    {
        Apply(message);
    }

    public Guid Id { get; } = Guid.NewGuid();

    public long? ConversationMessageId
    {
        get => _conversationMessageId;
        private set => SetProperty(ref _conversationMessageId, value);
    }

    public DateTimeOffset? CreatedAt
    {
        get => _createdAt;
        private set => SetProperty(ref _createdAt, value);
    }

    public int? ChargedCredits
    {
        get => _chargedCredits;
        private set
        {
            if (SetProperty(ref _chargedCredits, value))
            {
                OnPropertyChanged(nameof(HasMetadata));
                OnPropertyChanged(nameof(MetadataText));
            }
        }
    }

    public string? Model
    {
        get => _model;
        private set
        {
            if (SetProperty(ref _model, value))
            {
                OnPropertyChanged(nameof(HasMetadata));
                OnPropertyChanged(nameof(MetadataText));
            }
        }
    }

    public bool HasMetadata => ChargedCredits is > 0;

    public string MetadataText => ChargedCredits is > 0
        ? $"{ChargedCredits:N0} credits used"
        : string.Empty;

    public string Role
    {
        get => _role;
        set => SetProperty(ref _role, value);
    }

    public string Content
    {
        get => _content;
        set => SetProperty(ref _content, value);
    }

    public void Apply(AiConversationMessageDto message)
    {
        ConversationMessageId = message.Id;
        Role = message.Role;
        Content = KanbanTasker.Presentation.Models.KoraReadResultContent.ForMessage(message);
        CreatedAt = message.CreatedAt;
        ChargedCredits = message.ChargedCredits;
        Model = message.Model;
    }
}
