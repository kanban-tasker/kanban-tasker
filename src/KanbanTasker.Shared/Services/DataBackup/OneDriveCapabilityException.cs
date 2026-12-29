using System;

namespace KanbanTasker.Shared.Services;

public enum OneDriveCapabilityIssue
{
    SharePointOnlineLicenseRequired
}

public sealed class OneDriveCapabilityException(
    OneDriveCapabilityIssue issue,
    string message) : InvalidOperationException(message)
{
    public OneDriveCapabilityIssue Issue { get; } = issue;
}
