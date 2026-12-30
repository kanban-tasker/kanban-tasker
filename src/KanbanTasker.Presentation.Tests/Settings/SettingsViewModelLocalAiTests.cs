using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class SettingsViewModelLocalAiTests
{
    [Fact]
    public async Task DisabledLegacyImportDoesNotInvokeMigrationOrChangeSavedState()
    {
        var fixture = CreateFixture(WorkspaceDataMode.Local, hasSavedKey: false, legacyMigrationEnabled: false);

        Assert.False(fixture.ViewModel.IsLegacyMigrationEnabled);
        var result = await fixture.ViewModel.ImportLegacyDatabaseAsync("must-not-open.db");

        Assert.False(result.Success);
        Assert.Equal("Legacy import is disabled for this app configuration.", result.Message);
        Assert.Null(fixture.Settings.Get<string?>("LegacyMigrationLastSource", null));
        Assert.False(fixture.ViewModel.IsLegacyMigrationBusy);
    }

    [Fact]
    public void NormalConfigurationKeepsLegacyImportAvailable()
    {
        Assert.True(CreateFixture(WorkspaceDataMode.Local, hasSavedKey: false).ViewModel.IsLegacyMigrationEnabled);
    }

    [Theory]
    [InlineData(WorkspaceDataMode.Local, false, true, false, true)]
    [InlineData(WorkspaceDataMode.Local, true, true, false, true)]
    [InlineData(WorkspaceDataMode.Cloud, false, false, false, false)]
    [InlineData(WorkspaceDataMode.Cloud, true, false, true, true)]
    public void PresentationState_ReflectsModeAndSavedCredential(
        WorkspaceDataMode mode,
        bool hasSavedKey,
        bool showSettings,
        bool showNotice,
        bool showSection)
    {
        var fixture = CreateFixture(mode, hasSavedKey);

        Assert.Equal(hasSavedKey, fixture.ViewModel.HasSavedLocalAiKey);
        Assert.Equal(showSettings, fixture.ViewModel.ShowLocalAiSettings);
        Assert.Equal(showNotice, fixture.ViewModel.ShowSavedLocalAiKeyNotice);
        Assert.Equal(showSection, fixture.ViewModel.ShowLocalAiSection);
        Assert.Equal(mode == WorkspaceDataMode.Local, fixture.ViewModel.CanConfigureLocalAi);
        Assert.Equal(hasSavedKey, fixture.ViewModel.ClearLocalOpenAiKeyCommand.CanExecute(null));
    }

    [Fact]
    public async Task ModeRoundTrip_PreservesCredentialAndSelectedModel()
    {
        var fixture = CreateFixture(WorkspaceDataMode.Local, hasSavedKey: true);
        fixture.Settings.Set("LocalOpenAiModel", "gpt-5-mini");

        await fixture.DataMode.SetModeAsync(WorkspaceDataMode.Cloud);

        Assert.False(fixture.ViewModel.ShowLocalAiSettings);
        Assert.True(fixture.ViewModel.ShowSavedLocalAiKeyNotice);
        fixture.ViewModel.SelectedLocalOpenAiModelId = "gpt-5";
        Assert.Equal("gpt-5-mini", fixture.Settings.Get("LocalOpenAiModel", string.Empty));

        await fixture.DataMode.SetModeAsync(WorkspaceDataMode.Local);

        Assert.True(fixture.ViewModel.ShowLocalAiSettings);
        Assert.False(fixture.ViewModel.ShowSavedLocalAiKeyNotice);
        Assert.True(fixture.ViewModel.HasSavedLocalAiKey);
        Assert.Equal("gpt-5-mini", fixture.ViewModel.SelectedLocalOpenAiModelId);
    }

    [Fact]
    public async Task CloudMode_BlocksSavingButAllowsExplicitRemoval()
    {
        var fixture = CreateFixture(WorkspaceDataMode.Cloud, hasSavedKey: true);

        Assert.False(fixture.ViewModel.SaveLocalOpenAiKeyCommand.CanExecute("sk-not-a-real-key"));
        await fixture.ViewModel.SaveLocalOpenAiKeyCommand.ExecuteAsync("sk-not-a-real-key");
        Assert.Equal(0, fixture.Credentials.SaveCount);

        await fixture.ViewModel.ClearLocalOpenAiKeyCommand.ExecuteAsync(null);

        Assert.Equal(1, fixture.Credentials.ClearCount);
        Assert.False(fixture.ViewModel.HasSavedLocalAiKey);
        Assert.False(fixture.ViewModel.ShowLocalAiSection);
        Assert.False(fixture.ViewModel.ClearLocalOpenAiKeyCommand.CanExecute(null));
    }

    [Fact]
    public async Task LocalMode_SaveRefreshesCredentialStateAndCommands()
    {
        var fixture = CreateFixture(WorkspaceDataMode.Local, hasSavedKey: false);

        Assert.True(fixture.ViewModel.SaveLocalOpenAiKeyCommand.CanExecute("sk-not-a-real-key"));
        Assert.False(fixture.ViewModel.ClearLocalOpenAiKeyCommand.CanExecute(null));

        await fixture.ViewModel.SaveLocalOpenAiKeyCommand.ExecuteAsync("sk-not-a-real-key");

        Assert.Equal(1, fixture.Credentials.SaveCount);
        Assert.True(fixture.ViewModel.HasSavedLocalAiKey);
        Assert.True(fixture.ViewModel.ClearLocalOpenAiKeyCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettingsDescribeOnlyTheConfiguredService(bool serverSignIn)
    {
        var settings = CreateFixture(WorkspaceDataMode.Local, hasSavedKey: false, serverSignIn: serverSignIn).ViewModel;
        Assert.Equal(serverSignIn ? "Account" : "Account & plan", settings.AccountSettingsHeading);
        Assert.Equal(serverSignIn ? "Open Account" : "Open Account & plan", settings.OpenAccountLabel);
        Assert.Equal(!serverSignIn, settings.AccountSettingsDescription.Contains("Free Cloud"));
        Assert.Equal(!serverSignIn, settings.ReminderRegistrationDescription.Contains("Kanban Cloud"));
        Assert.Equal(!serverSignIn, settings.TodoImportDescription.Contains("Personal"));
        Assert.Equal(!serverSignIn, settings.TodoPermissionDescription.Contains("Personal"));
    }

    [Fact]
    public async Task LocalOnlySettingsKeepLocalPreferencesWithoutRemoteAccountActions()
    {
        var view = CreateFixture(WorkspaceDataMode.Local, hasSavedKey: true, serverSignIn: true, localOnly: true).ViewModel;
        await view.InitializeAsync();
        Assert.False(view.ShowOnlineServices);
        Assert.False(view.ShowWindowsCloudRemindersCard);
        Assert.False(view.ShowLocalOneDriveBackupSection);
        Assert.False(view.SignInOneDriveCommand.CanExecute(null));
        Assert.True(view.CanConfigureLocalAi);
        Assert.True(view.HasSavedLocalAiKey);
    }

    private static Fixture CreateFixture(WorkspaceDataMode mode, bool hasSavedKey, bool? legacyMigrationEnabled = null,
        bool serverSignIn = false, bool localOnly = false)
    {
        var settings = new FakeSettingsService();
        var credentials = new FakeLocalOpenAiCredentialService(hasSavedKey);
        var dataMode = new FakeWorkspaceDataModeService(mode) { IsLocalOnly = localOnly };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["LegacyMigration:Enabled"] = legacyMigrationEnabled?.ToString()
        }).Build();
        var backend = Stub<IBackendSessionService>();
        ((DefaultDispatchProxy)(object)backend).ServerSignIn = serverSignIn;
        var account = new AccountPlanViewModel(settings, configuration,
            Stub<IGraphAuthService>(), Stub<IClientBillingService>(),
            Stub<IBillingCheckoutPresentation>(), Stub<IExternalAuthReturnCoordinator>(),
            backend, Stub<ICloudSessionReconciliationService>(), dataMode,
            Stub<ILocalToCloudMigrationService>(), Stub<ICloudToLocalOffboardingService>(),
            Stub<KanbanTasker.Presentation.Services.ICloudWorkspaceDiscoveryService>());
        var viewModel = new SettingsViewModel(settings, configuration,
            Stub<IOneDriveBackupService>(), Stub<IGraphAuthService>(), Stub<IMicrosoftTodoSyncService>(),
            Stub<ILegacyKanbanMigrationService>(), credentials, dataMode, account);

        return new Fixture(viewModel, settings, credentials, dataMode);
    }

    private static T Stub<T>() where T : class => DispatchProxy.Create<T, DefaultDispatchProxy>();

    private sealed record Fixture(
        SettingsViewModel ViewModel,
        FakeSettingsService Settings,
        FakeLocalOpenAiCredentialService Credentials,
        FakeWorkspaceDataModeService DataMode);

    private sealed class FakeSettingsService : ISettingsService
    {
        private readonly Dictionary<string, object?> _values = [];

        public event EventHandler<string>? SettingChanged;

        public T Get<T>(string key, T defaultValue) =>
            _values.TryGetValue(key, out var value) && value is T typed ? typed : defaultValue;

        public void Set<T>(string key, T value)
        {
            _values[key] = value;
            SettingChanged?.Invoke(this, key);
        }
    }

    private sealed class FakeLocalOpenAiCredentialService(bool hasSavedKey) : ILocalOpenAiCredentialService
    {
        public bool HasSavedKey { get; private set; } = hasSavedKey;
        public int SaveCount { get; private set; }
        public int ClearCount { get; private set; }

        public bool HasApiKey() => HasSavedKey;
        public Task<string?> GetApiKeyAsync() => Task.FromResult<string?>(HasSavedKey ? "not-returned-to-view-model" : null);

        public Task SaveApiKeyAsync(string apiKey)
        {
            SaveCount++;
            HasSavedKey = true;
            return Task.CompletedTask;
        }

        public Task ClearApiKeyAsync()
        {
            ClearCount++;
            HasSavedKey = false;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeWorkspaceDataModeService(WorkspaceDataMode mode) : IWorkspaceDataModeService
    {
        public event EventHandler? ModeChanged;

        public bool IsLocalOnly { get; init; }
        public WorkspaceDataMode CurrentMode { get; private set; } = mode;
        public bool IsCloudMode => CurrentMode == WorkspaceDataMode.Cloud;

        public Task SetModeAsync(WorkspaceDataMode mode)
        {
            CurrentMode = mode;
            ModeChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public string GetSelectedWorkspaceSettingKey() => "SelectedWorkspace";
    }

    public class DefaultDispatchProxy : DispatchProxy
    {
        public bool ServerSignIn { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "get_UsesServerSignIn") return ServerSignIn;
            var returnType = targetMethod?.ReturnType ?? typeof(void);
            if (returnType == typeof(void))
            {
                return null;
            }

            if (returnType == typeof(Task))
            {
                return Task.CompletedTask;
            }

            if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var resultType = returnType.GetGenericArguments()[0];
                var defaultValue = resultType.IsValueType ? Activator.CreateInstance(resultType) : null;
                return typeof(Task)
                    .GetMethod(nameof(Task.FromResult))!
                    .MakeGenericMethod(resultType)
                    .Invoke(null, [defaultValue]);
            }

            return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
        }
    }
}
