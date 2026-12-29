using System;

namespace KanbanTasker.Shared.Services;

public sealed class CloudWorkspaceSignInRequiredException(string message, Exception? innerException = null)
    : Exception(message, innerException);
