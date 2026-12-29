using KanbanTasker.Shared.Dto;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;

namespace KanbanTasker.WinUI.Views.Dialogs;

public sealed class WorkspaceEditorDialog : ContentDialog
{
    private readonly TextBox _nameBox;
    private readonly TextBox _descriptionBox;

    public WorkspaceEditorDialog(XamlRoot xamlRoot, WorkspaceDto? workspace = null)
    {
        XamlRoot = xamlRoot;
        Behaviors.DialogTheme.SetFollowWindow(this, true);
        Title = workspace is null ? "Create workspace" : "Edit workspace";
        PrimaryButtonText = workspace is null ? "Create" : "Save";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;

        var availableContentWidth = xamlRoot.Size.Width > 0
            ? Math.Max(280, xamlRoot.Size.Width - 112)
            : 500;
        var contentWidth = Math.Min(520, availableContentWidth);

        _nameBox = new TextBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Header = "Workspace name",
            PlaceholderText = "Marketing, Personal, Client work...",
            Text = workspace?.Name ?? string.Empty,
            MaxLength = 160
        };
        _descriptionBox = new TextBox
        {
            Header = "Description",
            PlaceholderText = "Optional short note for this workspace",
            Text = workspace?.Description ?? string.Empty,
            AcceptsReturn = true,
            MaxLength = 500,
            MinHeight = 120,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            TextWrapping = TextWrapping.Wrap
        };

        Content = new StackPanel
        {
            Width = contentWidth,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Spacing = 12,
            Children =
            {
                _nameBox,
                _descriptionBox
            }
        };

        _nameBox.TextChanged += (_, _) => UpdatePrimaryButtonState();
        Opened += (_, _) =>
        {
            _nameBox.Focus(FocusState.Programmatic);
            if (workspace is not null)
            {
                _nameBox.SelectAll();
            }
        };
        UpdatePrimaryButtonState();
    }

    public string WorkspaceName => _nameBox.Text.Trim();
    public string WorkspaceDescription => _descriptionBox.Text.Trim();

    private void UpdatePrimaryButtonState()
    {
        IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(_nameBox.Text);
    }
}
