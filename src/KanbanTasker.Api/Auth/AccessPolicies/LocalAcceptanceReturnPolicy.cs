namespace KanbanTasker.Api.Auth;

/// <summary>Prevents the isolated local package callback from becoming a hosted return destination.</summary>
internal static class LocalAcceptanceReturnPolicy
{
    public static bool IsAllowed(string environmentName, IEnumerable<string> destinations) =>
        environmentName.Equals("Development", StringComparison.OrdinalIgnoreCase) ||
        destinations.All(destination =>
            !destination.Trim().StartsWith("kanban-community-local-acceptance:", StringComparison.OrdinalIgnoreCase));
}
