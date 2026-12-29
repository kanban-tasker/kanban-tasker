namespace KanbanTasker.Api.Identity;

/// <summary>Never includes Redis connection details, identity keys or token data.</summary>
public sealed class IdentityTokenCacheUnavailableException() : Exception("The shared identity cache is temporarily unavailable.");
