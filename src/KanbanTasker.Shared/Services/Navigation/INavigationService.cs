using KanbanTasker.Shared.Enums;
using System;

namespace KanbanTasker.Shared.Services
{
    public interface INavigationService
    {
        event Action<NavigationPageKeys>? PageKeyNavigated;

        object MainFrame { get; set; }
        void NavigateTo(Type type);
        void NavigateTo(Type type, object parameter);
        void NavigateTo(NavigationPageKeys pageKey);
        void NavigateTo(NavigationPageKeys pageKey, object parameter);
        void NavigateToDefaultView();
        void NavigateToSettings();
        void NavigateBack();
    }
}
