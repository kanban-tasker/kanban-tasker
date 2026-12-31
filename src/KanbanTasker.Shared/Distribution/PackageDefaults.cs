namespace KanbanTasker;

/// <summary>Identity values which must match the installed package and its registered callbacks.</summary>
public static class PackageDefaults
{
    public const string Scheme = "kanban-community";
    public const string Staging = Scheme + "-staging";
    public const string Acceptance = Scheme + "-local-acceptance";
    public const string DataFolder = "KanbanTaskerCommunity";
}
