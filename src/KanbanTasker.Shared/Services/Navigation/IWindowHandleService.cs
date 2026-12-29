using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace KanbanTasker.Shared.Services
{
    public interface IWindowHandleService
    {
        IntPtr GetWindowHandle();
        void SetWindowHandle(IntPtr handle);
    }
}
