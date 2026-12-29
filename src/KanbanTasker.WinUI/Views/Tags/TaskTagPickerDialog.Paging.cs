using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Views;

public sealed partial class TaskTagPickerDialog
{
    private readonly TagPickerState _tagPicker = new();
    private IClientTagCatalogSession? _tagSession;
    private bool _tagProfileResolved;
    private bool _renderingTags;
    private TagPickerSelection? _confirmedPagedSelection;

    private async Task<bool> TryLoadPagedTagsAsync()
    {
        if (_catalogService is not IClientTagCatalogSessionFactory factory)
            return false;

        if (_tagProfileResolved && _tagSession is null)
            return false;

        try
        {
            SetBusy(true);

            if (!_tagProfileResolved)
            {
                var session = await factory.OpenTagSessionAsync(_workspaceId, _lifetime.Token);

                if (_isClosed)
                {
                    session?.Dispose();
                    return true;
                }

                _tagSession = session;
                _tagProfileResolved = true;
                _tagPicker.SetSelection(_initialNames);
            }

            if (_tagSession is null)
                return false;

            await RefreshPagedTagsAsync();
        }
        catch
        {
            if (!_isClosed)
            {
                _loadFailed = true;
                StatusText.Text = "Tags could not be loaded. Retry when this workspace is available.";
                RetryButton.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            if (!_isClosed)
                SetBusy(_tagPicker.IsLoading);
        }

        return true;
    }

    private async Task RefreshPagedTagsAsync()
    {
        if (_isClosed || _tagSession is null)
            return;

        SetBusy(true);
        await _tagPicker.RefreshAsync(_tagSession, SearchBox.Text.Trim());

        if (_isClosed)
            return;

        _loaded = true;
        RenderPagedTags();
    }

    private void RenderPagedTags()
    {
        _renderingTags = true;
        try
        {
            // Selected names remain accessible even when outside the discovery window.
            var rows = _tagPicker.SelectedTags.Concat(_tagPicker.Pages.Items)
                .DistinctBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            for (var index = _allItems.Count - 1; index >= 0; index--)
            {
                var item = _allItems[index];

                if (rows.Any(tag => tag.Name.Equals(item.Tag.Name, StringComparison.OrdinalIgnoreCase)))
                    continue;

                item.PropertyChanged -= TagItem_PropertyChanged;
                _allItems.RemoveAt(index);
                _visibleItems.Remove(item);
            }

            for (var index = 0; index < rows.Length; index++)
            {
                var tag = rows[index];
                var item = _allItems.FirstOrDefault(row => row.Tag.Name.Equals(tag.Name, StringComparison.OrdinalIgnoreCase));

                if (item is null)
                {
                    item = new(tag, false);
                    item.PropertyChanged += TagItem_PropertyChanged;
                    _allItems.Insert(index, item);
                    _visibleItems.Insert(index, item);
                }
                else
                {
                    _allItems.Move(_allItems.IndexOf(item), index);
                    _visibleItems.Move(_visibleItems.IndexOf(item), index);
                    item.Tag = tag;
                }

                item.IsSelected = _tagPicker.SelectedNames.Contains(tag.Name, StringComparer.OrdinalIgnoreCase);
            }
        }
        finally { _renderingTags = false; }

        _loadFailed = !_tagPicker.IsLoading && !_tagPicker.IsReady;
        StatusText.Text = _tagPicker.Error;
        PageCountText.Text = _tagPicker.CountText;
        RetryButton.Visibility = _loadFailed ? Visibility.Visible : Visibility.Collapsed;
        LoadMoreTagsButton.Visibility = _tagPicker.Pages.CanLoadMore ? Visibility.Visible : Visibility.Collapsed;
        LoadMoreTagsButton.IsEnabled = _tagPicker.CanLoadMore;
        LoadPreviousTagsButton.Visibility = _tagPicker.Pages.HasEarlierResults ? Visibility.Visible : Visibility.Collapsed;
        LoadPreviousTagsButton.IsEnabled = _tagPicker.CanLoadPrevious;
        EmptyState.Visibility = _visibleItems.Count == 0 && _tagPicker.IsReady ? Visibility.Visible : Visibility.Collapsed;

        var query = SearchBox.Text.Trim();
        CreateTagButton.Visibility = query.Length > 0 && _tagPicker.IsReady
            && !_visibleItems.Any(item => item.Tag.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
                ? Visibility.Visible : Visibility.Collapsed;
        CreateTagText.Text = $"Create \"{query}\"";
        SetBusy(_tagPicker.IsLoading);
        UpdatePagedTagCommands();

        var generation = _tagPicker.WindowGeneration;
        TagViewport.WindowChanged(() => !_isClosed && _tagPicker.OwnsWindow(generation));
        UpdateSelectionSummary();
    }

    private async void LoadMoreTagsButton_Click(object sender, RoutedEventArgs args)
        => await LoadPagedWindowAsync(false);

    private async void LoadPreviousTagsButton_Click(object sender, RoutedEventArgs args)
        => await LoadPagedWindowAsync(true);

    private async Task LoadPagedWindowAsync(bool previous)
    {
        if (previous ? !_tagPicker.CanLoadPrevious : !_tagPicker.CanLoadMore)
            return;

        SetBusy(true);

        if (previous)
            await _tagPicker.LoadPreviousAsync();
        else
            await _tagPicker.LoadMoreAsync();

        if (!_isClosed)
            RenderPagedTags();
    }

    private void AddPagedDraftTag()
    {
        try
        {
            _tagPicker.SetDraftSelection(SearchBox.Text, true);
            RenderPagedTags();
        }
        catch (ArgumentException exception) { StatusText.Text = exception.Message; }
    }

    private async Task ApplyPagedTagsAsync(ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;

        var deferral = args.GetDeferral();
        _isApplying = true;
        SetBusy(true);
        try
        {
            if (await _tagPicker.ApplyAsync(_lifetime.Token) && !_isClosed && _tagSession?.IsCurrent == true)
            {
                _confirmedPagedSelection = _tagPicker.CaptureConfirmedSelection();
                _catalogChangedNotifier.NotifyChanged(_workspaceId);
                args.Cancel = false;
            }
            else if (!_isClosed)
                RenderPagedTags();
        }
        finally
        {
            _isApplying = false;

            if (!_isClosed)
                SetBusy(false);

            deferral.Complete();
        }
    }
}
