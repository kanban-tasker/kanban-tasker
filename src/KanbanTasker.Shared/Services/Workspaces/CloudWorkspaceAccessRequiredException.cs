using System;

namespace KanbanTasker.Shared.Services;

public sealed class CloudWorkspaceAccessRequiredException(string message, Exception? innerException = null)
    : Exception(message, innerException);
