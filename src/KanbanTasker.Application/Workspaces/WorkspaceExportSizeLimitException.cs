namespace KanbanTasker.Application.Workspaces;

public sealed class WorkspaceExportSizeLimitException() : Exception("The export package exceeds the 190 GiB limit.");
