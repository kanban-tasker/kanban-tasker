using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Views;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.UI.ApplicationSettings;

namespace KanbanTasker.WinUI.Services
{
    public class PageTypeResolver(IWorkspaceDataModeService dataModeService) : IPageTypeResolver
    {
        public Type GetPageType(NavigationPageKeys pageKey)
        {
            if (dataModeService.IsLocalOnly && pageKey is NavigationPageKeys.MicrosoftTodoPage or NavigationPageKeys.AccountPlanPage)
                return typeof(SettingsView);

            switch (pageKey)
            {
                case NavigationPageKeys.HomePage:
                    return typeof(HomeView);
                case NavigationPageKeys.WorkspacesPage:
                    return typeof(WorkspacesView);
                case NavigationPageKeys.WorkspaceTagsPage:
                    return typeof(WorkspaceTagsView);
                case NavigationPageKeys.MyPlatePage:
                    return typeof(MyPlateView);
                case NavigationPageKeys.BoardsPage:
                    return typeof(BoardsView);
                case NavigationPageKeys.ListsPage:
                    return typeof(ListsView);
                case NavigationPageKeys.CalendarPage:
                    return typeof(TaskCalendarView);
                case NavigationPageKeys.SchedulerPage:
                    return typeof(TaskSchedulerView);
                case NavigationPageKeys.MicrosoftTodoPage:
                    return typeof(MicrosoftTodoView);
                case NavigationPageKeys.AiAssistantPage:
                    return typeof(AiAssistantView);
                case NavigationPageKeys.AccountPlanPage:
                    return typeof(AccountPlanView);
                case NavigationPageKeys.SettingsPage:
                    return typeof(SettingsView);
                default:
                    throw new NotImplementedException("Page type not implemented for the given key.");
            }
        }
    }
}
