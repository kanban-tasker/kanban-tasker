using CommunityToolkit.Mvvm.ComponentModel;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Views;

public sealed partial class TaskTagPickerDialog : ContentDialog
{
    private const string DefaultTagColor = "#4F8EF7";
    private readonly IWorkspaceTagCatalogService _catalogService;
    private readonly IWorkspaceTagCatalogChangedNotifier _catalogChangedNotifier;
    private readonly int _workspaceId;
    private readonly HashSet<string> _initialNames;
    private readonly ObservableCollection<TaskTagPickerItem> _allItems = [];
    private readonly ObservableCollection<TaskTagPickerItem> _visibleItems = [];
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _dialogToken;
    private Func<int, CancellationToken, Task>? _legacyDelete;
    private IDisposable? _deleteOwner;
    private readonly HashSet<string> _deletedNames = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyCollection<string> DeletedNames => _deletedNames;
    private bool _deleting;
    private bool _loaded;
    private bool _loadFailed;
    private bool _isBusy;
    private bool _isApplying;
    private bool _isClosed;
    private bool _listening;

    public TaskTagPickerDialog(
        IWorkspaceTagCatalogService catalogService,
        IWorkspaceTagCatalogChangedNotifier catalogChangedNotifier,
        int workspaceId,
        IEnumerable<string> selectedNames)
    {
        _dialogToken = _lifetime.Token;
        InitializeComponent();
        _catalogService = catalogService;
        _catalogChangedNotifier = catalogChangedNotifier;
        _workspaceId = workspaceId;
        Closing += (_, args) => { if (_deleting) args.Cancel = true; };
        _initialNames = selectedNames
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        StatusText.RegisterPropertyChangedCallback(TextBlock.TextProperty, UpdateLabelVisibility);
        PageCountText.RegisterPropertyChangedCallback(TextBlock.TextProperty, UpdateLabelVisibility);
        TagsList.ItemsSource = _visibleItems;
        Opened += TaskTagPickerDialog_Opened;
        Closed += TaskTagPickerDialog_Closed;
        PrimaryButtonClick += TaskTagPickerDialog_PrimaryButtonClick;
        UpdateSelectionSummary();
    }

    private static void UpdateLabelVisibility(DependencyObject sender, DependencyProperty property)
    {
        var label = (TextBlock)sender;
        label.Visibility = string.IsNullOrWhiteSpace(label.Text) ? Visibility.Collapsed : Visibility.Visible;
        label.Margin = new Thickness(0, 8, 0, 0);
    }

    public IReadOnlyList<string> SelectedNames =>
        _tagSession is not null ? _confirmedPagedSelection?.Names ?? _tagPicker.SelectedNames :
        _allItems
            .Where(item => item.IsSelected)
            .Select(item => item.Tag.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public IReadOnlyList<TaskTagDto> SelectedTags =>
        _tagSession is not null ? _confirmedPagedSelection?.Tags ?? _tagPicker.SelectedTags.ToList() :
        _allItems
            .Where(item => item.IsSelected)
            .Select(item => item.Tag)
            .OrderBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private async void TaskTagPickerDialog_Opened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        if (_loaded)
        {
            return;
        }

        await LoadTagsAsync();
    }

    private async Task LoadTagsAsync()
    {
        if (_isClosed) return;
        // Showing a dialog can fail before Opened. Only a displayed picker needs notifications.
        if (!_listening)
        {
            _catalogChangedNotifier.CatalogChanged += CatalogChangedNotifier_CatalogChanged;
            _listening = true;
        }
        if (await TryLoadPagedTagsAsync()) return;
        var selectedNames = _loaded
            ? SelectedNames.ToHashSet(StringComparer.OrdinalIgnoreCase)
            : _initialNames;
        SetBusy(true);
        StatusText.Text = string.Empty;
        RetryButton.Visibility = Visibility.Collapsed;
        _loadFailed = false;
        try
        {
            if (_legacyDelete is null)
            {
                if (_catalogService is KanbanTasker.WinUI.Services.DataMode.ModeAwareWorkspaceTagCatalogService modeAware)
                    (_legacyDelete, _deleteOwner) = modeAware.CapturePickerDeletion(_workspaceId);
                else
                    _legacyDelete = (id, token) => _catalogService.DeleteTagAsync(_workspaceId, id, token);
            }
            var tags = await _catalogService.GetTagsAsync(_workspaceId, _dialogToken);
            // An in-flight local read can finish after the dialog closes.
            _dialogToken.ThrowIfCancellationRequested();
            _allItems.Clear();
            foreach (var tag in tags.OrderBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase))
            {
                var item = new TaskTagPickerItem(tag, selectedNames.Contains(tag.Name));
                item.PropertyChanged += TagItem_PropertyChanged;
                _allItems.Add(item);
            }

            foreach (var missing in selectedNames.Where(name =>
                         !_allItems.Any(item => item.Tag.Name.Equals(name, StringComparison.OrdinalIgnoreCase))))
            {
                var item = new TaskTagPickerItem(
                    new TaskTagDto { Name = missing, ColorHex = DefaultTagColor },
                    isSelected: true);
                item.PropertyChanged += TagItem_PropertyChanged;
                _allItems.Add(item);
            }

            _loaded = true;
            ApplyFilter();
        }
        catch (OperationCanceledException) when (_dialogToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (_isClosed) return;
            _loadFailed = true;
            RetryButton.Visibility = Visibility.Visible;
            StatusText.Text = SafeMessage(ex, "Tags could not be loaded. Try again.");
        }
        finally
        {
            if (!_isClosed)
            {
                SetBusy(false);
                UpdateSelectionSummary();
            }
        }
    }

    private async void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_tagSession is not null) await RefreshPagedTagsAsync();
        else ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = SearchBox.Text.Trim();
        _visibleItems.Clear();
        foreach (var item in _allItems.Where(item =>
                     query.Length == 0 || item.Tag.Name.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            _visibleItems.Add(item);
        }

        var exactMatch = query.Length > 0 &&
                         _allItems.Any(item => item.Tag.Name.Equals(query, StringComparison.OrdinalIgnoreCase));
        CreateTagButton.Visibility = query.Length > 0 && !exactMatch ? Visibility.Visible : Visibility.Collapsed;
        CreateTagText.Text = query.Length > 0 ? $"Create \"{query}\"" : string.Empty;
        EmptyState.Visibility = _visibleItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CreateTagButton_Click(object sender, RoutedEventArgs e)
    {
        if (_tagSession is not null) { AddPagedDraftTag(); return; }
        var name = SearchBox.Text.Trim();
        if (name.Length == 0 || name.Length > 120)
        {
            StatusText.Text = "Tag names must contain 1 to 120 characters.";
            return;
        }

        var existing = _allItems.FirstOrDefault(item =>
            item.Tag.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.IsSelected = true;
        }
        else
        {
            var item = new TaskTagPickerItem(
                new TaskTagDto { Name = name, ColorHex = DefaultTagColor },
                isSelected: true);
            item.PropertyChanged += TagItem_PropertyChanged;
            _allItems.Add(item);
        }

        SearchBox.Text = string.Empty;
        StatusText.Text = string.Empty;
        ApplyFilter();
        UpdateSelectionSummary();
    }

    private void ClearAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (_tagSession is not null)
        {
            foreach (var name in _tagPicker.SelectedNames.ToArray()) _tagPicker.SetDraftSelection(name, false);
            RenderPagedTags();
            return;
        }
        foreach (var item in _allItems)
        {
            item.IsSelected = false;
        }

        UpdateSelectionSummary();
    }

    private async Task DeleteConfirmedTagAsync(TaskTagDto tag)
    {
        if (_isBusy || _deleting || _isClosed ||
            tag.Id <= 0 || !_visibleItems.Any(row => row.Tag.Id == tag.Id && row.Tag.Name == tag.Name)) return;
        _deleting = true;
        SetBusy(true);
        try
        {
            if (_tagSession is { } session) await session.DeleteAsync(tag.Id, _dialogToken);
            else if (_legacyDelete is { } delete) await delete(tag.Id, _dialogToken);
            else throw new InvalidOperationException("The workspace tag list is unavailable.");
            _deletedNames.Add(tag.Name);
            _initialNames.Remove(tag.Name);
            if (_tagSession is not null) _tagPicker.SetDraftSelection(tag.Name, false);
            foreach (var row in _allItems.Where(row => row.Tag.Id == tag.Id).ToArray())
            {
                row.PropertyChanged -= TagItem_PropertyChanged;
                _allItems.Remove(row);
                _visibleItems.Remove(row);
            }
            _catalogChangedNotifier.NotifyChanged(_workspaceId);
            await LoadTagsAsync();
        }
        catch (OperationCanceledException)
        {
            if (!_isClosed) StatusText.Text = "Reopen Tags in the current workspace to continue.";
        }
        catch (Exception)
        {
            if (!_isClosed) StatusText.Text = "Could not confirm the deletion. Check the workspace tag list before trying again.";
        }
        finally
        {
            _deleting = false;
            if (!_isClosed) SetBusy(false);
        }
    }

    private void DeleteTagButton_Click(object sender, RoutedEventArgs args)
    {
        if (_isBusy || _deleting || sender is not Button { DataContext: TaskTagPickerItem item } anchor) return;
        if (item.Tag.Id <= 0)
        {
            RemoveDraftTag(item);
            return;
        }

        var flyout = new Flyout();
        var tag = item.Tag;
        var confirm = new Button { Content = "Delete tag" };
        confirm.Click += async (_, _) =>
        {
            flyout.Hide();
            await DeleteConfirmedTagAsync(tag);
        };
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => flyout.Hide();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(cancel);
        actions.Children.Add(confirm);
        var content = new StackPanel { Spacing = 12, MaxWidth = 268 };
        content.Children.Add(new TextBlock { Text = $"Delete “{item.Tag.Name}”?", TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock { Text = "This removes the tag from all tasks and list items in this workspace. This cannot be undone.", TextWrapping = TextWrapping.Wrap });
        content.Children.Add(actions);
        flyout.Content = content;
        flyout.ShowAt(anchor);
    }

    private void RemoveDraftTag(TaskTagPickerItem item)
    {
        if (_tagSession is not null)
        {
            _tagPicker.SetDraftSelection(item.Tag.Name, false);
            RenderPagedTags();
            return;
        }

        item.PropertyChanged -= TagItem_PropertyChanged;
        _allItems.Remove(item);
        ApplyFilter();
        UpdateSelectionSummary();
    }

    private async void RetryButton_Click(object sender, RoutedEventArgs e) => await LoadTagsAsync();

    private void TagCheckBox_Click(object sender, RoutedEventArgs e) => UpdateSelectionSummary();

    private void TagItem_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TaskTagPickerItem.IsSelected))
        {
            if (_tagSession is not null && !_renderingTags && sender is TaskTagPickerItem item)
            {
                try { _tagPicker.SetDraftSelection(item.Tag.Name, item.IsSelected); }
                catch (ArgumentException exception)
                {
                    _renderingTags = true;
                    try { item.IsSelected = _tagPicker.SelectedNames.Contains(item.Tag.Name, StringComparer.OrdinalIgnoreCase); }
                    finally { _renderingTags = false; }
                    StatusText.Text = exception.Message;
                }
            }
            UpdateSelectionSummary();
        }
    }

    private async void TaskTagPickerDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_tagSession is not null) { await ApplyPagedTagsAsync(args); return; }
        var pending = _allItems.Where(item => item.IsSelected && item.Tag.Id <= 0).ToArray();
        if (pending.Length == 0)
        {
            return;
        }

        var deferral = args.GetDeferral();
        args.Cancel = true;
        _isApplying = true;
        SetBusy(true);
        try
        {
            foreach (var item in pending)
            {
                try
                {
                    item.Tag = await _catalogService.SaveTagAsync(
                        _workspaceId,
                        new TaskTagDto { Name = item.Tag.Name, ColorHex = DefaultTagColor },
                        _dialogToken);
                }
                catch
                {
                    var current = await _catalogService.GetTagsAsync(_workspaceId, _dialogToken);
                    var existing = current.FirstOrDefault(tag =>
                        tag.Name.Equals(item.Tag.Name, StringComparison.OrdinalIgnoreCase));
                    if (existing == null)
                    {
                        throw;
                    }

                    item.Tag = existing;
                }
            }

            _catalogChangedNotifier.NotifyChanged(_workspaceId);
            args.Cancel = false;
        }
        catch (OperationCanceledException) when (_dialogToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            StatusText.Text = SafeMessage(ex, "The new tag could not be created. Your selection is still here.");
        }
        finally
        {
            _isApplying = false;
            if (!_isClosed)
            {
                SetBusy(false);
            }
            deferral.Complete();
        }
    }

    private void UpdateSelectionSummary()
    {
        var count = _allItems.Count(item => item.IsSelected);
        SelectedCountText.Text = count == 1 ? "1 tag selected" : $"{count} tags selected";
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        LoadingRing.IsActive = busy;
        IsPrimaryButtonEnabled = !busy && !_loadFailed;
        SearchBox.IsEnabled = !busy;
        TagsList.IsEnabled = !busy || _tagSession is not null && _tagPicker.OwnsWindow(_tagPicker.WindowGeneration)
            && _tagPicker.Pages.Items.Count > 0;
        foreach (var item in _allItems) item.CanSelect = !busy && !_loadFailed;
        ClearAllButton.IsEnabled = !busy && !_loadFailed;
        CreateTagButton.IsEnabled = !busy;
    }

    private void CatalogChangedNotifier_CatalogChanged(object? sender, int workspaceId)
    {
        if (_isClosed || workspaceId != _workspaceId || !_loaded || _isApplying || _deleting
            || _isBusy && _tagSession is null)
        {
            return;
        }

        DispatcherQueue.TryEnqueueObserved(async () => await LoadTagsAsync());
    }

    private void TaskTagPickerDialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        if (_isClosed) return;
        _isClosed = true;
        if (_listening) _catalogChangedNotifier.CatalogChanged -= CatalogChangedNotifier_CatalogChanged;
        _tagViewport?.Unloaded();
        try { _lifetime.Cancel(); }
        finally
        {
            _lifetime.Dispose();
            _deleteOwner?.Dispose();
            _tagPicker.Dispose();
            _tagSession?.Dispose();
        }
    }

    private static string SafeMessage(Exception exception, string fallback) =>
        exception is ArgumentException or InvalidOperationException
            ? exception.Message
            : fallback;
}

public sealed class TaskTagPickerItem : ObservableObject
{
    private TaskTagDto _tag;
    private bool _isSelected;
    private bool _canSelect = true;

    public TaskTagPickerItem(TaskTagDto tag, bool isSelected)
    {
        _tag = tag;
        _isSelected = isSelected;
    }

    public TaskTagDto Tag
    {
        get => _tag;
        set
        {
            if (SetProperty(ref _tag, value))
            {
                OnPropertyChanged(nameof(DeleteLabel));
            }
        }
    }

    public string DeleteLabel => Tag.Id > 0
        ? $"Delete {Tag.Name} from workspace"
        : $"Remove {Tag.Name} from this selection";

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public bool CanSelect
    {
        get => _canSelect;
        set => SetProperty(ref _canSelect, value);
    }
}
