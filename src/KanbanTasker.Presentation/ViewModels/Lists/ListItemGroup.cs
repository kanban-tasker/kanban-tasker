using KanbanTasker.Presentation.Models;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace KanbanTasker.Presentation.ViewModels;

public sealed class ListItemGroup(string title, IEnumerable<ListItemCard> items)
{
    public string Title { get; } = title;
    public ObservableCollection<ListItemCard> Items { get; } = new(items);
}
