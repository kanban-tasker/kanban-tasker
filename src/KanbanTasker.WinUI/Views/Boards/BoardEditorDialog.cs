using KanbanTasker.Shared.Models.Common;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Views.Dialogs;

public sealed class BoardEditorDialog : ContentDialog
{
    private readonly TextBox _nameBox;
    private readonly TextBox _descriptionBox;
    private readonly TextBlock _nameErrorText;
    private readonly TextBlock _saveErrorText;

    public BoardEditorDialog(
        XamlRoot xamlRoot,
        string? boardName = null,
        string? boardDescription = null)
    {
        var isCreating = boardName is null;

        XamlRoot = xamlRoot;
        Behaviors.DialogTheme.SetFollowWindow(this, true);
        Title = isCreating ? "Create board" : "Board details";
        PrimaryButtonText = isCreating ? "Create" : "Save";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;

        var availableContentWidth = xamlRoot.Size.Width > 0
            ? Math.Max(280, xamlRoot.Size.Width - 112)
            : 500;
        var contentWidth = Math.Min(520, availableContentWidth);

        _nameBox = new TextBox
        {
            Header = "Board name",
            PlaceholderText = "Project roadmap, Personal tasks...",
            Text = boardName ?? string.Empty,
            MaxLength = BoardInputPolicy.MaximumNameLength,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _descriptionBox = new TextBox
        {
            Header = "Description",
            PlaceholderText = "Optional board notes",
            Text = boardDescription ?? string.Empty,
            AcceptsReturn = true,
            MaxLength = BoardInputPolicy.MaximumDescriptionLength,
            MinHeight = 120,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            TextWrapping = TextWrapping.Wrap
        };
        _nameErrorText = new TextBlock
        {
            Text = "Board name is required.",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        _saveErrorText = new TextBlock
        {
            Text = "Board could not be saved. Try again.",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        Content = new StackPanel
        {
            Width = contentWidth,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Spacing = 12,
            Children =
            {
                _nameBox,
                _nameErrorText,
                _descriptionBox,
                _saveErrorText
            }
        };

        _nameBox.TextChanged += (_, _) => UpdatePrimaryButtonState();
        Opened += (_, _) =>
        {
            _nameBox.Focus(FocusState.Programmatic);
            if (!isCreating)
            {
                _nameBox.SelectAll();
            }
        };
        UpdatePrimaryButtonState();
    }

    public string BoardName => _nameBox.Text.Trim();

    public string BoardDescription => _descriptionBox.Text.Trim();

    public void ShowSaveError(string? message = null)
    {
        _saveErrorText.Text = string.IsNullOrWhiteSpace(message)
            ? "Board could not be saved. Try again."
            : message;
        _saveErrorText.Visibility = Visibility.Visible;
    }

    public async Task<bool> ShowForSaveAsync(Func<string, string, Task<bool>> saveAsync)
    {
        var saved = false;
        async void HandlePrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                _saveErrorText.Visibility = Visibility.Collapsed;
                saved = await saveAsync(BoardName, BoardDescription);
                args.Cancel = !saved;
                if (!saved)
                {
                    ShowSaveError();
                }
            }
            catch
            {
                saved = false;
                args.Cancel = true;
                ShowSaveError();
            }
            finally
            {
                deferral.Complete();
            }
        }

        PrimaryButtonClick += HandlePrimaryButtonClick;
        try
        {
            await ShowAsync();
            return saved;
        }
        finally
        {
            PrimaryButtonClick -= HandlePrimaryButtonClick;
        }
    }

    private void UpdatePrimaryButtonState()
    {
        var input = BoardInputPolicy.Validate(_nameBox.Text, _descriptionBox.Text);
        IsPrimaryButtonEnabled = input.IsValid;
        _nameErrorText.Visibility = input.ErrorCode == BoardInputPolicy.NameRequiredCode
            ? Visibility.Visible
            : Visibility.Collapsed;
    }
}
