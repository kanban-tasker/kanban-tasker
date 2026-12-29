using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Shared.Services;

/// <summary>The user and local authentication generation committed by identity removal.</summary>
public sealed record BackendIdentityUnlinkResult(AuthUserDto User, long AuthenticationGeneration);
