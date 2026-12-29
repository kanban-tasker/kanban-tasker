namespace KanbanTasker.Shared.Services;

/// <summary>Allows a current desktop page to handle section navigation without recreation.</summary>
public interface IPageSectionNavigator
{
    bool NavigateToSection(object? parameter);
}
