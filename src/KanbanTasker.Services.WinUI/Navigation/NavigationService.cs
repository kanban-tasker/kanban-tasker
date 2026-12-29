using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace KanbanTasker.Services.WinUI.Navigation
{
    public class NavigationService : INavigationService
    {
        private readonly IPageTypeResolver _pageTypeResolver;
        public object MainFrame { get; set; }
        public event Action<NavigationPageKeys>? PageKeyNavigated;

        public NavigationService(IPageTypeResolver pageTypeResolver)
        {
            _pageTypeResolver = pageTypeResolver;
        }

        private bool Navigate(Type pageType, object? parameter = null)
        {
            if (MainFrame is Frame frame)
            {
                if (frame.Content?.GetType() == pageType && frame.Content is IPageSectionNavigator sections)
                    return sections.NavigateToSection(parameter);
                var accepted = parameter == null ? frame.Navigate(pageType) : frame.Navigate(pageType, parameter);
                // Frame can accept a request whose Navigating handler then cancels it.
                // Only report the requested key when that destination actually became the content.
                return accepted && frame.Content?.GetType() == pageType;
            }
            return false;
        }

        public void NavigateTo(Type type)
        {
            Navigate(type);
        }

        public void NavigateTo(Type type, object parameter)
        {
            Navigate(type, parameter);
        }

        public void NavigateTo(NavigationPageKeys pageKey)
        {
            var pageType = _pageTypeResolver.GetPageType(pageKey);
            if (Navigate(pageType)) PageKeyNavigated?.Invoke(pageKey);
        }

        public void NavigateTo(NavigationPageKeys pageKey, object parameter)
        {
            var pageType = _pageTypeResolver.GetPageType(pageKey);
            if (Navigate(pageType, parameter)) PageKeyNavigated?.Invoke(pageKey);
        }

        public void NavigateToDefaultView()
        {
            //var defaultPageType = _pageTypeResolver.GetPageType(NavigationPageKeys.ChatPage);
            //Navigate(defaultPageType);
        }

        public void NavigateToSettings()
        {
            //var settingsPageType = _pageTypeResolver.GetPageType(NavigationPageKeys.SettingsPage);
            //Navigate(settingsPageType);
        }

        public void NavigateBack()
        {
            if (MainFrame is Frame { CanGoBack: true } frame)
            {
                frame.GoBack();
            }
        }
    }
}
