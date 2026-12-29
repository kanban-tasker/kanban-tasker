using KanbanTasker.Shared.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace KanbanTasker.Shared.Services
{
    public interface IPageTypeResolver
    {
        Type GetPageType(NavigationPageKeys pageKey);
    }
}
