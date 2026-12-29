namespace KanbanTasker.Api.Auth;

/// <summary>Receipt-only read: usable without a live session CSRF token, but still origin checked.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ReadOnlyDeletionStatusAttribute : Attribute;
