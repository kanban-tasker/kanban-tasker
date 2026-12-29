using KanbanTasker.Presentation.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace KanbanTasker.WinUI.Helpers;

internal sealed class BoardColumnSubscriptions : IDisposable
{
    private readonly ObservableCollection<PresentationColumn> _columns;
    private readonly NotifyCollectionChangedEventHandler _collectionChanged;
    private readonly PropertyChangedEventHandler _columnChanged;
    private readonly HashSet<PresentationColumn> _subscribed = new(ReferenceEqualityComparer.Instance);
    private bool _disposed;

    public BoardColumnSubscriptions(
        ObservableCollection<PresentationColumn> columns,
        NotifyCollectionChangedEventHandler collectionChanged,
        PropertyChangedEventHandler columnChanged)
    {
        _columns = columns;
        _collectionChanged = collectionChanged;
        _columnChanged = columnChanged;
        _columns.CollectionChanged += ColumnsChanged;
        foreach (var column in _columns)
        {
            Subscribe(column);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _columns.CollectionChanged -= ColumnsChanged;
        foreach (var column in _subscribed)
        {
            column.PropertyChanged -= ColumnChanged;
        }

        _subscribed.Clear();
    }

    private void ColumnsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_disposed || !ReferenceEquals(sender, _columns))
        {
            return;
        }

        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            ResetSubscriptions();
        }

        if (e.OldItems != null)
        {
            foreach (PresentationColumn column in e.OldItems)
            {
                if (!_columns.Contains(column))
                {
                    Unsubscribe(column);
                }
            }
        }

        if (e.NewItems != null)
        {
            foreach (PresentationColumn column in e.NewItems)
            {
                Subscribe(column);
            }
        }

        _collectionChanged(sender, e);
    }

    private void ResetSubscriptions()
    {
        foreach (var column in _subscribed)
        {
            column.PropertyChanged -= ColumnChanged;
        }

        _subscribed.Clear();
        foreach (var column in _columns)
        {
            Subscribe(column);
        }
    }

    private void Subscribe(PresentationColumn column)
    {
        if (_subscribed.Add(column))
        {
            column.PropertyChanged += ColumnChanged;
        }
    }

    private void Unsubscribe(PresentationColumn column)
    {
        if (_subscribed.Remove(column))
        {
            column.PropertyChanged -= ColumnChanged;
        }
    }

    private void ColumnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_disposed && sender is PresentationColumn column && _subscribed.Contains(column))
        {
            _columnChanged(sender, e);
        }
    }
}
