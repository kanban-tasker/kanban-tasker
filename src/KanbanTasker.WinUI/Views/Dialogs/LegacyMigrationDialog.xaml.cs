using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Newtonsoft.Json;
using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace KanbanTasker.WinUI.Views;

public sealed partial class LegacyMigrationDialog : ContentDialog, INotifyPropertyChanged
{
    private readonly ILegacyKanbanMigrationService _migrationService;
    private readonly ISettingsService _settings;
    private bool _isBusy;
    private string _statusText = "Ready to import.";

    public LegacyMigrationDialog(
        string sourcePath,
        ILegacyKanbanMigrationService migrationService,
        ISettingsService settings)
    {
        SourcePath = sourcePath;
        _migrationService = migrationService;
        _settings = settings;
        InitializeComponent();
        PrimaryButtonClick += OnPrimaryButtonClick;
        SecondaryButtonClick += OnSecondaryButtonClick;
        CloseButtonClick += OnCloseButtonClick;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string SourcePath { get; }

    public bool ImportedSuccessfully { get; private set; }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetField(ref _statusText, value);
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        var deferral = args.GetDeferral();
        try
        {
            IsBusy = true;
            IsPrimaryButtonEnabled = false;
            IsSecondaryButtonEnabled = false;
            StatusText = "Creating backups and importing legacy data...";

            var result = await _migrationService.ImportAsync(SourcePath);
            _settings.Set("LegacyMigrationLastSource", SourcePath);
            _settings.Set("LegacyMigrationLastResult", JsonConvert.SerializeObject(result));

            if (result.Success)
            {
                ImportedSuccessfully = true;
                _settings.Set("LegacyMigrationCompleted", true);
                _settings.Set("LegacyMigrationSkipped", false);
                StatusText = $"{result.ToSummary()} Imported boards are ready in your local workspace.";
                PrimaryButtonText = string.Empty;
                SecondaryButtonText = string.Empty;
                CloseButtonText = "Close";
            }
            else
            {
                StatusText = result.Message;
                IsPrimaryButtonEnabled = true;
                IsSecondaryButtonEnabled = true;
            }
        }
        catch (Exception ex)
        {
            StatusText = $"Legacy import failed and the app can continue normally: {ex.Message}";
            IsPrimaryButtonEnabled = true;
            IsSecondaryButtonEnabled = true;
        }
        finally
        {
            IsBusy = false;
            deferral.Complete();
        }
    }

    private void OnSecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // "Not now" intentionally stores no state so the app can prompt again next launch.
    }

    private void OnCloseButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (!_settings.Get("LegacyMigrationCompleted", false))
        {
            _settings.Set("LegacyMigrationSkipped", true);
        }
    }

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
