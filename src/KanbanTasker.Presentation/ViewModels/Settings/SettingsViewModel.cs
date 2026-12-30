using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.Configuration;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace KanbanTasker.Presentation.ViewModels
{
    public sealed class SettingsViewModel : Observable
    {
        public SettingsViewModel(
            ISettingsService settings,
            IConfiguration configuration,
            IOneDriveBackupService oneDriveBackupService,
            IGraphAuthService graphAuthService,
            IMicrosoftTodoSyncService todoSyncService,
            ILegacyKanbanMigrationService legacyMigrationService,
            ILocalOpenAiCredentialService localOpenAiCredentialService,
            IWorkspaceDataModeService dataModeService,
            AccountPlanViewModel account)
        {
            _settings = settings;
            _configuration = configuration;
            _oneDriveBackupService = oneDriveBackupService;
            _graphAuthService = graphAuthService;
            _todoSyncService = todoSyncService;
            _legacyMigrationService = legacyMigrationService;
            _localOpenAiCredentialService = localOpenAiCredentialService;
            _dataModeService = dataModeService;
            _account = account;
            _account.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(AccountPlanViewModel.ShowCommerce))
                {
                    OnPropertyChanged(nameof(AccountSettingsHeading));
                    OnPropertyChanged(nameof(OpenAccountLabel));
                    OnPropertyChanged(nameof(AccountSettingsDescription));
                    OnPropertyChanged(nameof(TodoImportDescription));
                    OnPropertyChanged(nameof(TodoPermissionDescription));
                }
                if (args.PropertyName != nameof(AccountPlanViewModel.HasSignedInAccount)) return;
                OnPropertyChanged(nameof(ShowWindowsCloudRemindersCard));
                OnPropertyChanged(nameof(WindowsCloudReminderStatus));
            };
            SignInOneDriveCommand = new AsyncRelayCommand(SignInOneDriveAsync, CanUseOneDrive);
            SignOutOneDriveCommand = new AsyncRelayCommand(SignOutOneDriveAsync, CanUseOneDrive);
            BackupOneDriveCommand = new AsyncRelayCommand(() => BackupOneDriveAsync(), CanUseOneDrive);
            RestoreOneDriveCommand = new AsyncRelayCommand(() => RestoreOneDriveAsync(), CanUseOneDrive);
            DeleteOneDriveBackupCommand = new AsyncRelayCommand(DeleteOneDriveBackupAsync, CanUseOneDrive);
            RefreshOneDriveStatusCommand = new AsyncRelayCommand(RefreshOneDriveStatusAsync, CanUseOneDrive);
            SaveLocalOpenAiKeyCommand = new AsyncRelayCommand<string>(SaveLocalOpenAiKeyAsync, _ => CanConfigureLocalAi);
            ClearLocalOpenAiKeyCommand = new AsyncRelayCommand(ClearLocalOpenAiKeyAsync, () => HasSavedLocalAiKey);
            RefreshLegacyMigrationStatus();
            RefreshLocalAiPresentationState();
            _dataModeService.ModeChanged += (_, _) =>
            {
                RefreshLocalAiPresentationState();
                RefreshOneDriveModeState();
                OnPropertyChanged(nameof(IsCloudDataMode));
                OnPropertyChanged(nameof(ShowWindowsCloudRemindersCard));
                OnPropertyChanged(nameof(WindowsCloudReminderStatus));
                _ = RefreshOneDriveStatusAsync();
            };
        }

        private readonly AccountPlanViewModel _account;
        private readonly IGraphAuthService _graphAuthService;
        public string LastBackupText
        {
            get => _lastBackupText;
            private set => SetProperty(ref _lastBackupText, value);
        }
        public IAccountPlanSummary AccountSummary => _account;

        public string AccountSettingsHeading => _account.AccountTitle;
        public string OpenAccountLabel => $"Open {AccountSettingsHeading}";
        private bool ShowHostedPlans => _account.UsesHostedSignIn && _account.ShowCommerce;

        public string AccountSettingsDescription => ShowHostedPlans
            ? "Signing in, using cloud data, and upgrading are separate choices. Free Cloud does not require payment."
            : "Sign in to your server to use shared workspaces. Your local data stays on this device until you choose to move it.";

        public string ReminderRegistrationDescription => _account.UsesHostedSignIn
            ? "Kanban Cloud registers this Windows device for task reminder pushes automatically."
            : "Task reminder notifications depend on your server and device settings.";

        public string TodoImportDescription => ShowHostedPlans
            ? "Import is included with Personal. You can also manage an existing connection here."
            : "Import availability depends on your server settings. You can also manage an existing connection here.";

        public string TodoPermissionDescription => ShowHostedPlans
            ? "Microsoft To Do import is a beta Personal-plan integration and requires Microsoft Graph delegated permission Tasks.Read in the app registration"
            : "Microsoft To Do import requires the Tasks.Read delegated permission in the Microsoft Graph app registration.";

        public bool ShowOnlineServices => !_dataModeService.IsLocalOnly;

        public bool IsCloudDataMode => _dataModeService.IsCloudMode;
        public bool IsCloudWorkspaceTransitionRunning => _account.IsCloudWorkspaceTransitionRunning;

        public async Task InitializeAsync()
        {
            RefreshLocalAiPresentationState();
            RefreshOneDriveModeState();
            if (!ShowOnlineServices) return;
            await RefreshOneDriveStatusAsync();
            await _account.EnsureInitializedAsync();
            OnPropertyChanged(nameof(ShowWindowsCloudRemindersCard));
            OnPropertyChanged(nameof(WindowsCloudReminderStatus));
        }

        private readonly ISettingsService _settings;
        private readonly IConfiguration _configuration;
        private readonly IOneDriveBackupService _oneDriveBackupService;
        private readonly IMicrosoftTodoSyncService _todoSyncService;
        private readonly ILegacyKanbanMigrationService _legacyMigrationService;
        private readonly ILocalOpenAiCredentialService _localOpenAiCredentialService;
        private readonly IWorkspaceDataModeService _dataModeService;
        private bool _isOneDriveBusy;
        private bool _showOneDriveLicenseHelp;
        private bool _isLegacyMigrationBusy;
        private bool _hasSavedLocalAiKey;
        private string _oneDriveStatus = "Not connected";
        private string _oneDriveAccount = "No account";
        private string _lastBackupText = "No cloud backup found";
        private string _legacyMigrationStatus = "No legacy import has run.";
        private string _localAiStatus = "Local AI key not configured.";
        public string DefaultView
        {
            get => _settings.Get("DefaultView", "Home");
            set { _settings.Set("DefaultView", value); OnPropertyChanged(); }
        }

        public IReadOnlyList<AppAppearance> AppearanceOptions { get; } = Enum.GetValues<AppAppearance>();

        public AppAppearance Appearance
        {
            get => new AppearancePreferences(_settings).Read();
            set { new AppearancePreferences(_settings).Write(value); OnPropertyChanged(); }
        }

        public string DefaultDueTime
        {
            get => _settings.Get("DefaultDueTime", "17:00");
            set { _settings.Set("DefaultDueTime", value); OnPropertyChanged(); }
        }

        public bool MinimizeToSystemTray
        {
            get => _settings.Get(nameof(MinimizeToSystemTray), false);
            set { _settings.Set(nameof(MinimizeToSystemTray), value); OnPropertyChanged(); }
        }

        public bool CloseToSystemTray
        {
            get => _settings.Get(nameof(CloseToSystemTray), false);
            set { _settings.Set(nameof(CloseToSystemTray), value); OnPropertyChanged(); }
        }

        public bool EnableDueNotifications
        {
            get => _settings.Get("EnableDueNotifications", true);
            set { _settings.Set("EnableDueNotifications", value); OnPropertyChanged(); }
        }

        public bool UseColumnColors
        {
            get => _settings.Get("UseColumnColors", false);
            set { _settings.Set("UseColumnColors", value); OnPropertyChanged(); }
        }

        public bool CompactCompletedCards
        {
            get => _settings.Get("CompactCompletedCards", true);
            set { _settings.Set("CompactCompletedCards", value); OnPropertyChanged(); }
        }

        public bool OpenCalendarFullScreen
        {
            get => _settings.Get("OpenCalendarFullScreen", false);
            set { _settings.Set("OpenCalendarFullScreen", value); OnPropertyChanged(); }
        }

        public bool ShowAgendaAcrossWorkspaces
        {
            get => _settings.Get("ShowAgendaAcrossWorkspaces", false);
            set { _settings.Set("ShowAgendaAcrossWorkspaces", value); OnPropertyChanged(); }
        }

        public bool RestoreWindowPlacement
        {
            get => _settings.Get("RestoreWindowPlacement", true);
            set { _settings.Set("RestoreWindowPlacement", value); OnPropertyChanged(); }
        }

        public double DefaultColumnWidth
        {
            get => _settings.Get("DefaultColumnWidth", 260d);
            set { _settings.Set("DefaultColumnWidth", Math.Clamp(value, 180, 520)); OnPropertyChanged(); }
        }

        public bool MicrosoftTodoShowOnHome
        {
            get => _settings.Get("MicrosoftTodoShowOnHome", true);
            set { _settings.Set("MicrosoftTodoShowOnHome", value); OnPropertyChanged(); }
        }

        public bool MicrosoftTodoSyncOnStartup
        {
            get => _settings.Get("MicrosoftTodoSyncOnStartup", true);
            set { _settings.Set("MicrosoftTodoSyncOnStartup", value); OnPropertyChanged(); }
        }

        public string MicrosoftTodoHealthText
        {
            get
            {
                var summary = _todoSyncService.GetSyncSummary();
                var account = string.IsNullOrWhiteSpace(summary.AccountName)
                    ? _settings.Get("GraphLastAccountName", "No account")
                    : summary.AccountName;
                var refresh = summary.LastRefreshAt == null ? "not refreshed" : summary.LastRefreshAt.Value.LocalDateTime.ToString("g");
                return $"{account} - {summary.CachedTaskCount} cached task(s) available to import - last refresh {refresh}";
            }
        }

        public bool MicrosoftTodoMapImportantToHigh
        {
            get => _settings.Get("MicrosoftTodoMapImportantToHigh", true);
            set { _settings.Set("MicrosoftTodoMapImportantToHigh", value); OnPropertyChanged(); }
        }

        public bool MicrosoftTodoPreserveDates
        {
            get => _settings.Get("MicrosoftTodoPreserveDates", true);
            set { _settings.Set("MicrosoftTodoPreserveDates", value); OnPropertyChanged(); }
        }

        public bool IsOneDriveBusy
        {
            get => _isOneDriveBusy;
            private set
            {
                if (SetProperty(ref _isOneDriveBusy, value))
                {
                    RefreshOneDriveCommands();
                }
            }
        }

        public string OneDriveStatus
        {
            get => _oneDriveStatus;
            private set => SetProperty(ref _oneDriveStatus, value);
        }

        public bool ShowOneDriveLicenseHelp
        {
            get => _showOneDriveLicenseHelp;
            private set => SetProperty(ref _showOneDriveLicenseHelp, value);
        }

        public string OneDriveAccount
        {
            get => _oneDriveAccount;
            private set
            {
                if (SetProperty(ref _oneDriveAccount, value))
                {
                    OnPropertyChanged(nameof(ShowDisconnectOneDriveBackup));
                }
            }
        }

        public bool IsLegacyMigrationEnabled => _configuration.GetValue("LegacyMigration:Enabled", true);

        public bool IsLegacyMigrationBusy
        {
            get => _isLegacyMigrationBusy;
            private set => SetProperty(ref _isLegacyMigrationBusy, value);
        }

        public string LegacyMigrationStatus
        {
            get => _legacyMigrationStatus;
            private set => SetProperty(ref _legacyMigrationStatus, value);
        }

        public ICommand SignInOneDriveCommand { get; }
        public ICommand SignOutOneDriveCommand { get; }
        public ICommand BackupOneDriveCommand { get; }
        public ICommand RestoreOneDriveCommand { get; }
        public ICommand DeleteOneDriveBackupCommand { get; }
        public ICommand RefreshOneDriveStatusCommand { get; }
        public IAsyncRelayCommand<string> SaveLocalOpenAiKeyCommand { get; }
        public IAsyncRelayCommand ClearLocalOpenAiKeyCommand { get; }
        public IReadOnlyList<LocalAiModelOption> LocalOpenAiModels => LocalAiModelCatalog.Options;

        public string LocalAiStatus
        {
            get => _localAiStatus;
            private set => SetProperty(ref _localAiStatus, value);
        }

        public bool HasSavedLocalAiKey => _hasSavedLocalAiKey;

        public bool CanConfigureLocalAi => !_dataModeService.IsCloudMode;

        public bool ShowLocalAiSettings => CanConfigureLocalAi;

        public bool ShowSavedLocalAiKeyNotice => IsCloudDataMode && HasSavedLocalAiKey;

        public bool ShowLocalAiSection => ShowLocalAiSettings || ShowSavedLocalAiKeyNotice;

        public string LocalOpenAiModel
        {
            get => SelectedLocalOpenAiModelId;
            set => SetLocalOpenAiModel(value);
        }

        public string SelectedLocalOpenAiModelId
        {
            get => GetNormalizedLocalOpenAiModel();
            set => SetLocalOpenAiModel(value);
        }

        private string GetNormalizedLocalOpenAiModel()
        {
            var fallback = _configuration["OpenAI:LocalModel"] ?? _configuration["OpenAI:Model"] ?? LocalAiModelCatalog.DefaultModelId;
            var raw = _settings.Get("LocalOpenAiModel", fallback);
            var normalized = LocalAiModelCatalog.NormalizeModelId(raw);
            if (!string.Equals(raw, normalized, StringComparison.Ordinal))
            {
                _settings.Set("LocalOpenAiModel", normalized);
            }

            return normalized;
        }

        private void SetLocalOpenAiModel(string? value)
        {
            if (!CanConfigureLocalAi)
            {
                OnPropertyChanged(nameof(SelectedLocalOpenAiModelId));
                OnPropertyChanged(nameof(LocalOpenAiModel));
                return;
            }

            var normalized = LocalAiModelCatalog.NormalizeModelId(value);
            _settings.Set("LocalOpenAiModel", normalized);
            OnPropertyChanged(nameof(SelectedLocalOpenAiModelId));
            OnPropertyChanged(nameof(LocalOpenAiModel));
        }

        public bool ShowLocalOneDriveBackupSection => ShowOnlineServices && !_dataModeService.IsCloudMode;

        public bool ShowCloudOneDriveBackupNotice => _dataModeService.IsCloudMode;

        public bool ShowDisconnectOneDriveBackup =>
            _dataModeService.IsCloudMode &&
            CanUseOneDrive() &&
            !string.IsNullOrWhiteSpace(OneDriveAccount) &&
            !OneDriveAccount.Equals("No account", StringComparison.OrdinalIgnoreCase);

        public bool ShowWindowsCloudRemindersCard =>
            _dataModeService.IsCloudMode
            && _account.CurrentUser != null
            && IsWindowsCloudPushEnabled;

        public string WindowsCloudReminderStatus =>
            ShowWindowsCloudRemindersCard
                ? "Enabled. Registration will retry on startup and sign-in."
                : string.Empty;

        public async Task<LegacyKanbanMigrationResult> ImportLegacyDatabaseAsync(string path)
        {
            if (!IsLegacyMigrationEnabled)
            {
                return new LegacyKanbanMigrationResult { Message = "Legacy import is disabled for this app configuration." };
            }

            if (IsLegacyMigrationBusy)
            {
                return new LegacyKanbanMigrationResult { Message = "Legacy import is already running." };
            }

            try
            {
                IsLegacyMigrationBusy = true;
                LegacyMigrationStatus = "Importing legacy Kanban Tasker data...";
                var result = await _legacyMigrationService.ImportAsync(path);
                _settings.Set("LegacyMigrationLastSource", path);
                _settings.Set("LegacyMigrationLastResult", Newtonsoft.Json.JsonConvert.SerializeObject(result));
                if (result.Success)
                {
                    _settings.Set("LegacyMigrationCompleted", true);
                    _settings.Set("LegacyMigrationSkipped", false);
                }

                LegacyMigrationStatus = result.ToSummary();
                return result;
            }
            catch (Exception ex)
            {
                var result = new LegacyKanbanMigrationResult { SourcePath = path, Message = ex.Message };
                LegacyMigrationStatus = $"Legacy import failed: {ex.Message}";
                return result;
            }
            finally
            {
                IsLegacyMigrationBusy = false;
            }
        }

        private bool CanUseOneDrive() => ShowOnlineServices && !IsOneDriveBusy && !string.IsNullOrWhiteSpace(_configuration["Graph:ClientId"]);

        private bool IsWindowsCloudPushEnabled =>
            _configuration.GetValue("Notifications:CloudPush:Enabled", true)
            && _configuration.GetValue("Notifications:CloudPush:Windows:Enabled", false);

        private void RefreshLocalAiPresentationState()
        {
            _hasSavedLocalAiKey = _localOpenAiCredentialService.HasApiKey();
            LocalAiStatus = HasSavedLocalAiKey
                ? "Configured. The key is stored in Windows Credential Locker and is not written to appsettings."
                : "Not configured. Local AI stays disabled until you save your own OpenAI key.";

            OnPropertyChanged(nameof(HasSavedLocalAiKey));
            OnPropertyChanged(nameof(CanConfigureLocalAi));
            OnPropertyChanged(nameof(ShowLocalAiSettings));
            OnPropertyChanged(nameof(ShowSavedLocalAiKeyNotice));
            OnPropertyChanged(nameof(ShowLocalAiSection));
            SaveLocalOpenAiKeyCommand.NotifyCanExecuteChanged();
            ClearLocalOpenAiKeyCommand.NotifyCanExecuteChanged();
        }

        private async Task SaveLocalOpenAiKeyAsync(string? apiKey)
        {
            if (!CanConfigureLocalAi)
            {
                RefreshLocalAiPresentationState();
                return;
            }

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                LocalAiStatus = "Enter an OpenAI API key before saving.";
                return;
            }

            try
            {
                await _localOpenAiCredentialService.SaveApiKeyAsync(apiKey);
                RefreshLocalAiPresentationState();
            }
            catch (Exception ex)
            {
                LocalAiStatus = ex.Message;
            }
        }

        private async Task ClearLocalOpenAiKeyAsync()
        {
            await _localOpenAiCredentialService.ClearApiKeyAsync();
            RefreshLocalAiPresentationState();
        }

        private void RefreshLegacyMigrationStatus()
        {
            var completed = _settings.Get("LegacyMigrationCompleted", false);
            var skipped = _settings.Get("LegacyMigrationSkipped", false);
            var lastResult = _settings.Get("LegacyMigrationLastResult", string.Empty);
            if (!string.IsNullOrWhiteSpace(lastResult))
            {
                try
                {
                    var result = Newtonsoft.Json.JsonConvert.DeserializeObject<LegacyKanbanMigrationResult>(lastResult);
                    if (result != null)
                    {
                        LegacyMigrationStatus = result.ToSummary();
                        return;
                    }
                }
                catch
                {
                    // Keep the fallback status below.
                }
            }

            LegacyMigrationStatus = completed
                ? "Legacy import completed."
                : skipped
                    ? "Automatic legacy import was skipped. Manual import is still available."
                    : "No legacy import has run.";
        }

        private async Task SignInOneDriveAsync()
        {
            await RunOneDriveOperationAsync("Signing in...", async () =>
            {
                await _graphAuthService.SignInInteractiveAsync([]);
                await RefreshOneDriveStatusCoreAsync();
                OneDriveStatus = "Connected";
            });
        }

        private async Task SignOutOneDriveAsync()
        {
            await RunOneDriveOperationAsync("Signing out...", async () =>
            {
                await _graphAuthService.SignOutAsync();
                OneDriveAccount = "No account";
                OneDriveStatus = "Signed out";
                LastBackupText = "No cloud backup loaded";
                _settings.Set("OneDriveLastAccountName", string.Empty);
            });
        }

        public async Task BackupOneDriveAsync(CancellationToken cancellationToken = default, IProgress<string>? progress = null)
        {
            if (_dataModeService.IsCloudMode)
            {
                OneDriveStatus = "OneDrive backup is available in local workspace mode.";
                return;
            }

            await RunOneDriveOperationAsync("Creating backup...", async () =>
            {
                await _oneDriveBackupService.BackupAsync(cancellationToken, progress);
                _settings.Set("OneDriveLastBackupAt", DateTimeOffset.Now.ToString("O"));
                await RefreshOneDriveStatusCoreAsync(cancellationToken);
                OneDriveStatus = "Backup completed";
            });
        }

        public async Task RestoreOneDriveAsync(CancellationToken cancellationToken = default, IProgress<string>? progress = null)
        {
            if (_dataModeService.IsCloudMode)
            {
                OneDriveStatus = "Move this device to local mode before restoring a OneDrive backup.";
                return;
            }

            await RunOneDriveOperationAsync("Restoring backup...", async () =>
            {
                progress?.Report("Downloading backup...");
                await _oneDriveBackupService.RestoreAsync(cancellationToken, progress);
                OneDriveStatus = "Restore downloaded. Restart Kanban Tasker to apply it before continuing.";
            });
        }

        private async Task DeleteOneDriveBackupAsync()
        {
            if (_dataModeService.IsCloudMode)
            {
                OneDriveStatus = "OneDrive backup cleanup is available in local workspace mode.";
                return;
            }

            await RunOneDriveOperationAsync("Deleting cloud backup...", async () =>
            {
                await _oneDriveBackupService.DeleteBackupAsync();
                LastBackupText = "No cloud backup found";
                OneDriveStatus = "Cloud backup deleted";
            });
        }

        private async Task RefreshOneDriveStatusAsync()
        {
            await RunOneDriveOperationAsync("Refreshing OneDrive status...", () => RefreshOneDriveStatusCoreAsync());
        }

        private async Task RefreshOneDriveStatusCoreAsync(CancellationToken cancellationToken = default)
        {
            var account = await _graphAuthService.GetSignedInAccountAsync();
            if (!string.IsNullOrWhiteSpace(account))
            {
                OneDriveAccount = account;
                _settings.Set("OneDriveLastAccountName", account);
            }
            else
            {
                var lastAccount = _settings.Get("OneDriveLastAccountName", string.Empty);
                OneDriveAccount = string.IsNullOrWhiteSpace(lastAccount) ? "No account" : $"{lastAccount} (sign in required)";
            }

            if (string.IsNullOrWhiteSpace(_configuration["Graph:ClientId"]))
            {
                OneDriveStatus = "Configure Graph:ClientId in appsettings.json to enable OneDrive backup.";
                return;
            }

            if (string.IsNullOrWhiteSpace(account))
            {
                OneDriveStatus = "Sign in required";
                LastBackupText = "Sign in to check cloud backup status";
                return;
            }

            if (_dataModeService.IsCloudMode)
            {
                LastBackupText = "OneDrive backup is paused while this device uses Kanban cloud.";
                OneDriveStatus = "Local workspace mode only";
                return;
            }

            var metadata = await _oneDriveBackupService.GetBackupMetadataAsync(cancellationToken);
            LastBackupText = metadata == null
                ? "No cloud backup found"
                : $"Last backup {metadata.LastModified?.LocalDateTime:g} ({AccountPlanViewModel.FormatBytes(metadata.SizeBytes)})";
            OneDriveStatus = OneDriveAccount == "No account" ? "Ready to sign in" : "Connected";
        }

        private async Task RunOneDriveOperationAsync(string busyStatus, Func<Task> operation)
        {
            if (IsOneDriveBusy)
            {
                return;
            }

            try
            {
                IsOneDriveBusy = true;
                ShowOneDriveLicenseHelp = false;
                OneDriveStatus = busyStatus;
                await operation();
            }
            catch (OperationCanceledException)
            {
                OneDriveStatus = busyStatus.Contains("Restoring", StringComparison.OrdinalIgnoreCase)
                    ? "OneDrive restore was canceled."
                    : "OneDrive operation was canceled.";
            }
            catch (Exception ex)
            {
                ShowOneDriveLicenseHelp = ex is OneDriveCapabilityException
                {
                    Issue: OneDriveCapabilityIssue.SharePointOnlineLicenseRequired
                };
                OneDriveStatus = AccountPlanViewModel.FormatAuthError(ex);
            }
            finally
            {
                IsOneDriveBusy = false;
            }
        }

        private void RefreshOneDriveCommands()
        {
            (SignInOneDriveCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (SignOutOneDriveCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (BackupOneDriveCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (RestoreOneDriveCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (DeleteOneDriveBackupCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (RefreshOneDriveStatusCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(ShowDisconnectOneDriveBackup));
        }

        private void RefreshOneDriveModeState()
        {
            OnPropertyChanged(nameof(ShowLocalOneDriveBackupSection));
            OnPropertyChanged(nameof(ShowCloudOneDriveBackupNotice));
            OnPropertyChanged(nameof(ShowDisconnectOneDriveBackup));
            RefreshOneDriveCommands();
        }


    }
}
