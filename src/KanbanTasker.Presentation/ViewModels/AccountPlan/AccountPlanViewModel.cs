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
    public sealed partial class AccountPlanViewModel : Observable, IAccountPlanSummary
    {
        public bool HasSignedInAccount => CurrentUser != null;
        public string? AccountEmail => CurrentUser?.Email;
        private bool _hasVerifiedPlanDisplay;
        private bool _isCachedPlanDisplay;
        public string PlanSummary => !HasSignedInAccount
            ? "Sign in to check your cloud plan."
            : _isCachedPlanDisplay ? $"Last known plan: {BillingPlanDisplayName}"
            : IsCloudAccountResolving ? "Checking cloud plan..."
            : !_hasVerifiedPlanDisplay ? "Cloud plan unavailable. Open Account & plan to refresh."
            : $"Plan: {BillingPlanDisplayName}";
        public AccountPlanViewModel(
            ISettingsService settings,
            IConfiguration configuration,
            IGraphAuthService graphAuthService,
            IClientBillingService billingService,
            IBillingCheckoutPresentation billingCheckoutReturnCoordinator,
            IExternalAuthReturnCoordinator externalAuthReturnCoordinator,
            IBackendSessionService backendSessionService,
            ICloudSessionReconciliationService cloudSessionReconciliationService,
            IWorkspaceDataModeService dataModeService,
            ILocalToCloudMigrationService localToCloudMigrationService,
            ICloudToLocalOffboardingService cloudToLocalOffboardingService,
            ICloudWorkspaceDiscoveryService cloudWorkspaceDiscoveryService,
            IWorkspaceSelectionService? workspaceSelectionService = null,
            IClientAccountDeletionService? accountDeletion = null,
            IClientAccountDeletionSessionControl? accountDeletionSession = null,
            KanbanApiClient? regionalApiClient = null,
            ClientAccountDeletionObserver? deletionObserver = null)
        {
            _regionalApiClient = regionalApiClient;
            _uiContext = SynchronizationContext.Current;
            _settings = settings;
            _configuration = configuration;
            _graphAuthService = graphAuthService;
            _billingService = billingService;
            _billingCheckoutReturnCoordinator = billingCheckoutReturnCoordinator;
            _externalAuthReturnCoordinator = externalAuthReturnCoordinator;
            _backendSessionService = backendSessionService;
            // Sign-in routing is fixed by the build profile, independent of account/session changes.
            UsesHostedSignIn = !backendSessionService.UsesServerSignIn;
            var direct = !UsesHostedSignIn &&
                string.Equals(configuration["Authentication:Mode"], "Providers", StringComparison.OrdinalIgnoreCase);
            UsesOidc = !UsesHostedSignIn && !direct;
            HasMicrosoftProvider = UsesHostedSignIn || direct && configuration.GetValue<bool>("Authentication:Microsoft:Enabled");
            HasGoogleProvider = UsesHostedSignIn || direct && configuration.GetValue<bool>("Authentication:Google:Enabled");
            HasAppleProvider = UsesHostedSignIn || direct && configuration.GetValue<bool>("Authentication:AppleSignIn:Enabled");
            _cloudSessionReconciliationService = cloudSessionReconciliationService;
            _dataModeService = dataModeService;
            _localToCloudMigrationService = localToCloudMigrationService;
            _cloudToLocalOffboardingService = cloudToLocalOffboardingService;
            _cloudWorkspaceDiscoveryService = cloudWorkspaceDiscoveryService;
            _workspaceSelectionService = workspaceSelectionService;
            InitializeDeletionRecovery(accountDeletion, accountDeletionSession);
            _deletionObserver = deletionObserver;
            RefreshBillingStatusCommand = new AsyncRelayCommand(async () => await RefreshBillingStatusAsync());
            CheckPendingPaymentCommand = new AsyncRelayCommand(
                () => _billingCheckoutReturnCoordinator.CheckPaymentStatusAsync(),
                () => CanCheckPendingPayment);
            DismissPendingPaymentCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(
                () => _billingCheckoutReturnCoordinator.DismissPendingCheckoutBanner(),
                () => CanDismissPendingPayment);
            _billingCheckoutReturnCoordinator.ConfirmationProgressChanged += (_, _) =>
            {
                if (_uiContext is { } context && SynchronizationContext.Current != context)
                    context.Post(_ => RefreshCheckoutReturnPresentation(), null);
                else RefreshCheckoutReturnPresentation();
            };
            // Browser-based providers may not observe cancellation after control leaves the app.
            // The view-model generation and busy-state guards own exclusivity so a canceled,
            // abandoned provider task cannot keep its command disabled or apply a late result.
            SignInCloudWorkspaceCommand = new AsyncRelayCommand(
                SignInCloudWorkspaceAsync,
                () => HasMicrosoftProvider && CanSignInCloudWorkspace() && HasMicrosoftCloudSignInConfiguration,
                AsyncRelayCommandOptions.AllowConcurrentExecutions);
            SignInAppleCloudWorkspaceCommand = new AsyncRelayCommand(
                SignInAppleCloudWorkspaceAsync,
                () => HasAppleProvider && CanSignInCloudWorkspace(),
                AsyncRelayCommandOptions.AllowConcurrentExecutions);
            SignInGoogleCloudWorkspaceCommand = new AsyncRelayCommand(
                SignInGoogleCloudWorkspaceAsync,
                () => HasBrowserProvider && CanSignInCloudWorkspace(),
                AsyncRelayCommandOptions.AllowConcurrentExecutions);
            CancelCloudSignInCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(
                CancelCloudSignIn,
                () => ShowCancelCloudSignIn);
            LinkMicrosoftIdentityCommand = new AsyncRelayCommand(LinkMicrosoftIdentityAsync, () => HasMicrosoftProvider && !IsBillingBusy && CurrentUser != null);
            LinkAppleIdentityCommand = new AsyncRelayCommand(LinkAppleIdentityAsync, () => HasAppleProvider && !IsBillingBusy && CurrentUser != null);
            LinkGoogleIdentityCommand = new AsyncRelayCommand(LinkGoogleIdentityAsync, () => HasGoogleProvider && !IsBillingBusy && CurrentUser != null);
            SignOutCloudAccountCommand = new AsyncRelayCommand(SignOutCloudAccountAsync, () => CanSignOutCloudAccount);
            UnlinkIdentityCommand = new AsyncRelayCommand<UserIdentityDisplayItem>(UnlinkIdentityAsync, identity =>
                !IsBillingBusy && identity != null && GetUnlinkVerifiers(identity).Any());
            ManageBillingCommand = new AsyncRelayCommand(OpenBillingPortalAsync, () => CanUseCheckout && !IsBillingBusy && ShowBillingManagement);
            StartBillingCheckoutCommand = new AsyncRelayCommand<BillingPlanOption>(StartBillingCheckoutAsync,
                plan => CanUseCheckout && plan?.CheckoutAvailable == true && (UsesHostedSignIn || SubscriptionPlans.Contains(plan)) && !string.IsNullOrWhiteSpace(plan.PriceText) && CurrentUser != null && _hasVerifiedPlanDisplay && !IsCloudAccountResolving && !IsBillingBusy);
            SetUpCloudWorkspaceCommand = new AsyncRelayCommand(SetUpCloudWorkspaceAsync, () => !IsBillingBusy && ShowSetUpCloudWorkspace);
            KeepLocalWorkspaceCommand = new AsyncRelayCommand(KeepLocalWorkspaceAsync, () => !IsBillingBusy && ShowKeepLocalWorkspace);
            SaveCloudWorkspacesLocallyCommand = new AsyncRelayCommand(SaveCloudWorkspacesLocallyAsync, () => !IsBillingBusy && ShowSaveCloudWorkspacesLocally);
            UseCloudWorkspaceCommand = new AsyncRelayCommand(
                UseCloudWorkspaceAsync,
                () => !IsBillingBusy && ShowUseCloudWorkspace);
            DismissCloudMigrationInfoCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(DismissCloudMigrationInfo);
            DismissIdentityStatusCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(DismissIdentityStatus);
            _dataModeService.ModeChanged += (_, _) =>
            {
                RefreshWorkspaceDataModeStatus();
                RefreshCloudAccountState();
            };
            RefreshWorkspaceDataModeStatus();
            _backendSessionService.SessionChanged += BackendSessionChanged;
            CloudPlanComparisonPlans.CollectionChanged += (_, _) => OnPropertyChanged(nameof(DisplayedPlanComparisonPlans));
        }

        private SynchronizationContext? _uiContext;
        public IAsyncRelayCommand CheckPendingPaymentCommand { get; }
        public IRelayCommand DismissPendingPaymentCommand { get; }
        public string? PendingPaymentMessage => _billingCheckoutReturnCoordinator.PendingCheckoutMessage;
        public bool HasPendingPayment => PendingPaymentMessage is not null;
        public bool ShowPendingPaymentNotice => CanUseCheckout && HasPendingPayment && !_billingCheckoutReturnCoordinator.IsPendingCheckoutBannerDismissed;
        public bool CanDismissPendingPayment => ShowPendingPaymentNotice && !_billingCheckoutReturnCoordinator.IsConfirmingCheckout;
        public bool CanCheckPendingPayment => _billingCheckoutReturnCoordinator.CanCheckPaymentStatus;
        public string CheckPendingPaymentLabel => _billingCheckoutReturnCoordinator.IsConfirmingCheckout
            ? "Checking payment status…"
            : _billingCheckoutReturnCoordinator.PaymentStatusRetryAfter.TotalSeconds is > 0 and var seconds
                ? $"Check payment status ({Math.Ceiling(seconds):N0}s)" : "Check payment status";

        // Read-only projection of the app-scoped return owner. No billing/auth requests.
        public void RefreshCheckoutReturnPresentation()
        {
            if ((HasPendingPayment || _billingCheckoutReturnCoordinator.IsConfirmingCheckout)
                && BillingActionMessage.StartsWith("Checkout opened", StringComparison.OrdinalIgnoreCase))
                BillingActionMessage = string.Empty;
            OnPropertyChanged(nameof(PendingPaymentMessage));
            OnPropertyChanged(nameof(HasPendingPayment));
            OnPropertyChanged(nameof(ShowPendingPaymentNotice));
            OnPropertyChanged(nameof(CanDismissPendingPayment));
            OnPropertyChanged(nameof(CanCheckPendingPayment));
            OnPropertyChanged(nameof(CheckPendingPaymentLabel));
            CheckPendingPaymentCommand.NotifyCanExecuteChanged();
            DismissPendingPaymentCommand.NotifyCanExecuteChanged();
        }
        private (long Generation, BackendSessionChangeReason Reason)? _deferredSessionInvalidation;

        private void BackendSessionChanged(object? sender, BackendSessionChangedEventArgs e)
        {
            // The successful deletion operation owns local-mode handoff and display
            // cleanup. Its expected session removal must not invalidate that handoff.
            if (e.Reason == BackendSessionChangeReason.AccountDeleted && _isAccountRemovalRunning) return;
            if (e.Reason is not (BackendSessionChangeReason.SignedOut
                or BackendSessionChangeReason.AccountDeleted
                or BackendSessionChangeReason.Invalidated
                or BackendSessionChangeReason.EnvironmentAccessDenied)) return;

            // Fence pending responses immediately, even when invalidation arrives on
            // an HTTP worker. Observable collections are cleared on the UI context.
            long generation;
            CancellationTokenSource? abandoned;
            SynchronizationContext? context;
            lock (_cloudAuthenticationOperationLock)
            {
                generation = ++_cloudAuthenticationGeneration;
                abandoned = _cloudAuthenticationCancellation;
                _cloudAuthenticationCancellation = null;
                _isInteractiveCloudSignInPending = false;
                context = _uiContext;
                if (context is null) _deferredSessionInvalidation = (generation, e.Reason);
            }
            abandoned?.Cancel();
            abandoned?.Dispose();
            // The singleton may exist before any UI page initializes. Without a
            // captured context, retain the invalidation for UI initialization;
            // never mutate bound collections on the notifying HTTP worker.
            if (context is null) return;
            if (context != SynchronizationContext.Current)
                context.Post(_ => ApplySessionInvalidation(generation, e.Reason), null);
            else
                ApplySessionInvalidation(generation, e.Reason);
        }

        private void ApplySessionInvalidation(long generation, BackendSessionChangeReason reason)
        {
            if (generation != _cloudAuthenticationGeneration) return;
            ClearCloudWorkspaceDiscovery();
            ApplyCurrentUser(null);
            _settings.Set(CloudLastBillingSnapshotSetting, string.Empty);
            _settings.Set(CloudLastBillingSnapshotAtSetting, string.Empty);
            _settings.Set(CloudLastAccountHintSetting, string.Empty);
            var snapshot = UnverifiedCloudBilling(UsesHostedSignIn ? "Sign in again to check your cloud plan." : "Sign in again to check your workspace access.") with
            {
                Title = "Sign in required",
                State = reason == BackendSessionChangeReason.EnvironmentAccessDenied
                    ? ClientBillingState.EnvironmentAccessDenied : ClientBillingState.Unavailable
            };
            ApplyBillingSnapshot(snapshot, persistLastKnown: false);
            _isCloudSignInRequired = true;
            IdentityStatus = reason == BackendSessionChangeReason.EnvironmentAccessDenied
                ? CloudEnvironmentAccessDeniedException.SafeMessage
                : "Your cloud session ended. Sign in again to continue.";
            IsIdentityOperationInProgress = false;
            IdentityOperationText = string.Empty;
            BillingActionMessage = string.Empty;
            IsCloudAccountResolving = false;
            // A running transfer/account removal owns its blocking state until it exits safely.
            if (!IsCloudWorkspaceTransitionRunning && !_isAccountRemovalRunning) IsBillingBusy = false;
            RefreshCloudAccountState();
            RefreshBillingCommands();
            NotifyCloudSignInCancellationChanged();
        }

        private const string CloudSetupStartedAtSetting = "CloudWorkspace.SetupStartedAt";
        private const string CloudCheckoutStartedAtSetting = "CloudWorkspace.CheckoutStartedAt";
        private const string CloudAccessReadyAtSetting = "CloudWorkspace.AccessReadyAt";
        private const string CloudLastAccountHintSetting = "CloudWorkspace.LastAccountHint";
        private const string CloudLastBillingSnapshotSetting = "CloudWorkspace.LastBillingSnapshot";
        private const string CloudLastBillingSnapshotAtSetting = "CloudWorkspace.LastBillingSnapshotAt";
        private const string CloudKeepLocalAcknowledgedAtSetting = "CloudWorkspace.KeepLocalAcknowledgedAt";
        private const string CloudWorkspaceActiveInfoDismissedForSetting = "CloudWorkspace.ActiveInfoDismissedFor";
        private const string CloudAccountConnectedInfoDismissedForSetting = "CloudAccount.ConnectedInfoDismissedFor";

        private readonly ISettingsService _settings;
        private readonly IConfiguration _configuration;
        private readonly IGraphAuthService _graphAuthService;
        private readonly IClientBillingService _billingService;
        private readonly IBillingCheckoutPresentation _billingCheckoutReturnCoordinator;
        private readonly IExternalAuthReturnCoordinator _externalAuthReturnCoordinator;
        private readonly IBackendSessionService _backendSessionService;
        private readonly IWorkspaceSelectionService? _workspaceSelectionService;
        private readonly ICloudSessionReconciliationService _cloudSessionReconciliationService;
        private readonly IWorkspaceDataModeService _dataModeService;
        private readonly ILocalToCloudMigrationService _localToCloudMigrationService;
        private CloudMigrationRecovery _cloudMigrationRecovery = new(CloudMigrationRecoveryState.None, string.Empty);
        private int? _cloudMigrationRecoveryUserId;
        public bool HasPendingCloudMigration => CurrentUser?.Id == _cloudMigrationRecoveryUserId && _cloudMigrationRecovery.State == CloudMigrationRecoveryState.ResumeAvailable;
        public string CloudMigrationProgressText { get; private set; } = "Checking access and limits";
        private readonly ICloudToLocalOffboardingService _cloudToLocalOffboardingService;
        private readonly ICloudWorkspaceDiscoveryService _cloudWorkspaceDiscoveryService;
        private WorkspaceCatalogLoadResult? _cloudWorkspaceCatalog;
        private int? _cloudWorkspaceCatalogUserId;
        private long _cloudWorkspaceDiscoveryGeneration;
        private CloudWorkspacePrompt? _pendingCloudWorkspacePrompt;
        private bool _isBillingBusy;
        private bool _isCloudAccountResolving = true;
        private bool _hasInitialized;
        private string _billingStatus = "Billing applies only when Kanban Tasker is connected to the remote API.";
        private string _billingTitle = "Local/open mode";
        private string _billingPlan = "Local workspace";
        private string _billingPlanCode = string.Empty;
        private ClientBillingSnapshot _currentBillingSnapshot = ClientBillingSnapshot.LocalOpen();
        private string _billingManagement = "Billing disabled";
        private string _billingRenewal = "Not applicable";
        private string _billingWorkspaceAccess = "Available";
        private string _billingAiAccess = "Available";
        private string _billingBoardLimit = "Unlimited";
        private string _billingTaskLimit = "Unlimited";
        private string _billingStorageSummary = "Local attachments are not metered.";
        private string _billingStorageDetail = "Cloud storage limits apply only in cloud mode.";
        private double _billingStoragePercent;
        private bool _showBillingStorageMeter;
        private string _billingCreditsRemaining = "Not metered";
        private string _billingIncludedCredits = "Local AI is not metered.";
        private string _billingIncludedBalance = "0";
        private string _billingIncludedBalanceLabel = "Included balance";
        private string _billingCurrentPeriodCredits = "0 of 0";
        private string _billingRolledOverCredits = "0";
        private string _billingBonusCredits = "0";
        private string _billingOtherCredits = "0";
        private string _billingIncludedCreditStatus = string.Empty;
        private bool _showBillingIncludedPeriodBreakdown;
        private string _billingPurchasedCredits = "No paid credit wallet in local mode.";
        private string _billingUsedCredits = "0";
        private string _billingReservedCredits = "0";
        private string _billingActionMessage = string.Empty;
        private string _cloudActionMessage = string.Empty;
        public string CloudActionMessage
        {
            get => _cloudActionMessage;
            private set
            {
                if (!SetProperty(ref _cloudActionMessage, value)) return;
                OnPropertyChanged(nameof(HasCloudActionMessage));
                OnPropertyChanged(nameof(CloudActionSeverity));
            }
        }
        public bool HasCloudActionMessage => !string.IsNullOrWhiteSpace(CloudActionMessage);
        public string CloudActionSeverity => IsBillingActionWarning(CloudActionMessage) ? "Warning" : "Informational";
        private string _identityStatus = string.Empty;
        private string _identityStatusSeverity = "Informational";
        private bool _isIdentityOperationInProgress;
        private string _identityOperationText = string.Empty;
        private string _billingEmailText = "Not set";
        private string _billingEmailStatus = string.Empty;
        private string _workspaceDataModeStatus = "Local workspace active";
        private string _cloudMigrationStatus = "Local data is stored on this device.";
        private string _cloudMigrationActionTitle = "Local workspace active";
        private string _moveWorkspaceToCloudButtonText = "Move workspace to cloud";
        private bool _showCloudMigrationInfoBar = true;
        private bool _showIdentityInfoBar;
        private bool _showBillingManagement;
        private bool _showSubscriptionPlans;
        private bool _showCloudPlanComparison;
        private bool _showCreditPacks;
        private bool _canPurchaseAiCreditPacks = true;
        private string _aiCreditPackStatus = string.Empty;
        private bool _showSetUpCloudWorkspace;
        private bool _showKeepLocalWorkspace;
        private bool _showUseCloudWorkspace;
        private bool _showSaveCloudWorkspacesLocally;
        private bool _isBackendUnavailable;
        private bool _isCloudSignInRequired;
        private bool _hasCloudWorkspaceAccessFromSnapshot;
        private AuthUserDto? _currentUser;
        private SettingsBillingPresentationMode _billingPresentationMode = SettingsBillingPresentationMode.Local;
        private readonly object _cloudAuthenticationOperationLock = new();
        private CancellationTokenSource? _cloudAuthenticationCancellation;
        private long _cloudAuthenticationGeneration;
        private bool _isInteractiveCloudSignInPending;

        public ICommand RefreshBillingStatusCommand { get; }
        public ICommand SignInCloudWorkspaceCommand { get; }
        public ICommand SignInAppleCloudWorkspaceCommand { get; }
        public ICommand SignInGoogleCloudWorkspaceCommand { get; }
        public IRelayCommand CancelCloudSignInCommand { get; }
        public ICommand LinkMicrosoftIdentityCommand { get; }
        public ICommand LinkAppleIdentityCommand { get; }
        public ICommand LinkGoogleIdentityCommand { get; }
        public IAsyncRelayCommand SignOutCloudAccountCommand { get; }
        public IAsyncRelayCommand<UserIdentityDisplayItem> UnlinkIdentityCommand { get; }
        public ICommand ManageBillingCommand { get; }
        public IAsyncRelayCommand<BillingPlanOption> StartBillingCheckoutCommand { get; }
        private BillingPlanOption? _openingCheckoutPlan;
        // Presentation-only selection; checkout eligibility and dispatch remain command-owned.
        public BillingPlanOption? OpeningCheckoutPlan
        {
            get => _openingCheckoutPlan;
            private set => SetProperty(ref _openingCheckoutPlan, value);
        }

        public bool IsOpeningCheckoutFor(BillingPlanOption? plan) =>
            plan is not null && ReferenceEquals(OpeningCheckoutPlan, plan);
        public ICommand SetUpCloudWorkspaceCommand { get; }
        public ICommand KeepLocalWorkspaceCommand { get; }
        public IAsyncRelayCommand SaveCloudWorkspacesLocallyCommand { get; }
        public IAsyncRelayCommand UseCloudWorkspaceCommand { get; }
        public ICommand DismissCloudMigrationInfoCommand { get; }
        public ICommand DismissIdentityStatusCommand { get; }
        public ObservableCollection<BillingPlanOption> SubscriptionPlans { get; } = [];
        public ObservableCollection<BillingPlanOption> CreditPacks { get; } = [];
        public ObservableCollection<CloudBillingPlanDisplayItem> CloudPlanComparisonPlans { get; } = [];
        private readonly IReadOnlyList<CloudBillingPlanDisplayItem> _signedOutPlanPreview =
        [
            new("free", "Free Cloud", "Starter tier", "Included after sign-in",
                BuildFreeBenefitLines(1, 3, 75, 3, 30), false, false, false, string.Empty, false, string.Empty, null),
            new("personal_monthly", "Personal", "Paid cloud plan", "Sign in for current pricing",
                BuildPersonalBenefitLines(null).Select(text => new CloudPlanBenefit(text, true)).ToArray(), false, false, false, string.Empty, false, string.Empty, null)
        ];

        private bool _isKnownOpenBackend;
        public string AccountTitle => ShowCommerce ? "Account & plan" : "Account";
        private bool CanUseCheckout => UsesHostedSignIn || (_hasVerifiedPlanDisplay && _currentBillingSnapshot.IndependentCheckoutConfigured);
        public bool ShowHostedPlanAction => UsesHostedSignIn && ShowCommerce;
        public bool ShowServerPlans => !UsesHostedSignIn && ShowPlanComparison;
        public IReadOnlyList<CloudBillingPlanDisplayItem> ServerPlans => UsesHostedSignIn ? [] : CloudPlanComparisonPlans;
        public bool ShowCommerce => (UsesHostedSignIn || CurrentUser != null && _hasVerifiedPlanDisplay) && !_isKnownOpenBackend && !ShowCloudOpenBillingCard;
        public bool ShowSignedOutPlanPreview => UsesHostedSignIn && CurrentUser == null && !IsCloudAccountResolving
            && IsCloudWorkspaceEnabled && !ShowEnvironmentAccessDeniedCard && !ShowCloudOpenBillingCard && !_isKnownOpenBackend;
        public bool ShowPlanComparison => ShowSignedOutPlanPreview || (CurrentUser != null && ShowCloudPlanComparison);
        public IReadOnlyList<CloudBillingPlanDisplayItem> DisplayedPlanComparisonPlans =>
            ShowSignedOutPlanPreview ? _signedOutPlanPreview : CloudPlanComparisonPlans;
        public string PlanComparisonDescription => !UsesHostedSignIn
            ? "Plans and pricing are provided by your server."
            : ShowSignedOutPlanPreview
            ? "Explore Free Cloud and Personal. Sign in to check current plan details and pricing."
            : "Compare Free Cloud with the paid cloud plan before checkout.";
        public string SignedOutPlanExplanation =>
            "Free Cloud is included after sign-in. Upgrading is optional. Signing in does not upload your local data. After signing in, you can explicitly choose to move it to cloud.";
        public ObservableCollection<UserIdentityDto> LinkedIdentities { get; } = [];
        public ObservableCollection<UserIdentityDisplayItem> LinkedIdentityItems { get; } = [];
        public ObservableCollection<string> VerifiedBillingEmailOptions { get; } = [];

        public event EventHandler<CloudWorkspacePrompt>? CloudWorkspacePromptRequested;

        public string BillingStatus
        {
            get => _billingStatus;
            private set => SetProperty(ref _billingStatus, value);
        }

        public string BillingTitle
        {
            get => _billingTitle;
            private set => SetProperty(ref _billingTitle, value);
        }

        public string BillingPlan
        {
            get => _billingPlan;
            private set
            {
                if (SetProperty(ref _billingPlan, value))
                {
                    OnPropertyChanged(nameof(BillingPlanDisplayName));
                }
            }
        }

        public string BillingPlanDisplayName => UsesHostedSignIn ? FormatPlanDisplayName(BillingPlan) : BillingPlan;

        public string BillingManagement
        {
            get => _billingManagement;
            private set => SetProperty(ref _billingManagement, value);
        }

        public string BillingRenewal
        {
            get => _billingRenewal;
            private set => SetProperty(ref _billingRenewal, value);
        }

        public string BillingWorkspaceAccess
        {
            get => _billingWorkspaceAccess;
            private set => SetProperty(ref _billingWorkspaceAccess, value);
        }

        public string BillingAiAccess
        {
            get => _billingAiAccess;
            private set
            {
                if (SetProperty(ref _billingAiAccess, value))
                {
                    OnPropertyChanged(nameof(KoraAvailabilitySummary));
                }
            }
        }

        public string BillingBoardLimit
        {
            get => _billingBoardLimit;
            private set => SetProperty(ref _billingBoardLimit, value);
        }

        public string BillingTaskLimit
        {
            get => _billingTaskLimit;
            private set => SetProperty(ref _billingTaskLimit, value);
        }

        public string BillingStorageSummary
        {
            get => _billingStorageSummary;
            private set => SetProperty(ref _billingStorageSummary, value);
        }

        public string BillingStorageDetail
        {
            get => _billingStorageDetail;
            private set => SetProperty(ref _billingStorageDetail, value);
        }

        public double BillingStoragePercent
        {
            get => _billingStoragePercent;
            private set => SetProperty(ref _billingStoragePercent, value);
        }

        public bool ShowStoragePercentage => ShowBillingStorageMeter &&
            (UsesHostedSignIn || _currentBillingSnapshot.State != ClientBillingState.CloudOpen ||
                _currentBillingSnapshot.StorageUsage?.LimitBytes != 0);
        public bool ShowWorkspaceStorage => ShowBillingStorageMeter && ShowCloudOpenBillingCard;
        public bool ShowUsageStorage => ShowBillingStorageMeter && ShowCommerce;

        public string AccessUnavailableHeader => UsesHostedSignIn ? "Billing unavailable" : "Access unavailable";
        public string AccessUnavailableTitle => UsesHostedSignIn ? "Could not load billing" : "Could not verify access";
        private string WorkspaceAccessRequiredMessage => UsesHostedSignIn
            ? "Cloud workspace access is not active. Refresh billing or renew cloud access before switching this device to cloud."
            : "Your account does not currently have workspace access. Contact your administrator or retry.";
        private string RefreshTarget => UsesHostedSignIn ? "cloud billing" : "access";

        public bool ShowBillingStorageMeter
        {
            get => _showBillingStorageMeter;
            private set
            {
                if (!SetProperty(ref _showBillingStorageMeter, value)) return;
                OnPropertyChanged(nameof(ShowWorkspaceStorage));
                OnPropertyChanged(nameof(ShowUsageStorage));
                OnPropertyChanged(nameof(ShowStoragePercentage));
            }
        }

        public string BillingCreditsRemaining
        {
            get => _billingCreditsRemaining;
            private set => SetProperty(ref _billingCreditsRemaining, value);
        }

        public string BillingIncludedCredits
        {
            get => _billingIncludedCredits;
            private set => SetProperty(ref _billingIncludedCredits, value);
        }

        public string BillingIncludedBalance
        {
            get => _billingIncludedBalance;
            private set => SetProperty(ref _billingIncludedBalance, value);
        }

        public string BillingIncludedBalanceLabel
        {
            get => _billingIncludedBalanceLabel;
            private set => SetProperty(ref _billingIncludedBalanceLabel, value);
        }

        public string BillingCurrentPeriodCredits
        {
            get => _billingCurrentPeriodCredits;
            private set => SetProperty(ref _billingCurrentPeriodCredits, value);
        }

        public string BillingRolledOverCredits
        {
            get => _billingRolledOverCredits;
            private set => SetProperty(ref _billingRolledOverCredits, value);
        }

        public string BillingBonusCredits
        {
            get => _billingBonusCredits;
            private set => SetProperty(ref _billingBonusCredits, value);
        }

        public string BillingOtherCredits
        {
            get => _billingOtherCredits;
            private set => SetProperty(ref _billingOtherCredits, value);
        }

        public string BillingIncludedCreditStatus
        {
            get => _billingIncludedCreditStatus;
            private set => SetProperty(ref _billingIncludedCreditStatus, value);
        }

        public bool ShowBillingIncludedPeriodBreakdown
        {
            get => _showBillingIncludedPeriodBreakdown;
            private set => SetProperty(ref _showBillingIncludedPeriodBreakdown, value);
        }

        public string BillingPurchasedCredits
        {
            get => _billingPurchasedCredits;
            private set => SetProperty(ref _billingPurchasedCredits, value);
        }

        public string BillingUsedCredits
        {
            get => _billingUsedCredits;
            private set => SetProperty(ref _billingUsedCredits, value);
        }

        public string BillingReservedCredits
        {
            get => _billingReservedCredits;
            private set => SetProperty(ref _billingReservedCredits, value);
        }

        public string BillingActionMessage
        {
            get => _billingActionMessage;
            private set
            {
                if (SetProperty(ref _billingActionMessage, value))
                {
                    OnPropertyChanged(nameof(HasBillingActionMessage));
                    OnPropertyChanged(nameof(BillingActionSeverity));
                    OnPropertyChanged(nameof(ShowCloudSignInProgress));
                    OnPropertyChanged(nameof(CloudSignInProgressText));
                }
            }
        }

        public bool HasBillingActionMessage => !string.IsNullOrWhiteSpace(BillingActionMessage);

        public string BillingActionSeverity =>
            IsBillingActionWarning(BillingActionMessage) ? "Warning" : "Informational";

        public AuthUserDto? CurrentUser
        {
            get => _currentUser;
            private set
            {
                if (SetProperty(ref _currentUser, value))
                {
                    OnPropertyChanged(nameof(HasSignedInAccount));
                    NotifySectionAvailabilityChanged();
                    OnPropertyChanged(nameof(AccountEmail));
                    OnPropertyChanged(nameof(PlanSummary));
                    OnPropertyChanged(nameof(ShowSignInMethodsCard));
                    OnPropertyChanged(nameof(CurrentAccountText));
                    OnPropertyChanged(nameof(CloudAccountDescription));
                    OnPropertyChanged(nameof(CanSignOutCloudAccount));
                    OnPropertyChanged(nameof(CanChangeBillingEmail));
                    OnPropertyChanged(nameof(HasMicrosoftIdentity));
                    OnPropertyChanged(nameof(HasAppleIdentity));
                    OnPropertyChanged(nameof(HasGoogleIdentity));
                    OnPropertyChanged(nameof(ShowLinkMicrosoftIdentity));
                    OnPropertyChanged(nameof(ShowLinkAppleIdentity));
                    OnPropertyChanged(nameof(ShowLinkGoogleIdentity));
                    OnPropertyChanged(nameof(ShowBillingResolvingCard));
                    OnPropertyChanged(nameof(ShowCloudBillingDetailsResolvingCard));
                    OnPropertyChanged(nameof(ShowLocalBillingCard));
                    NotifyCloudSignInCancellationChanged();
                    RefreshBillingCommands();
                    CheckAccountDeletionCommand?.NotifyCanExecuteChanged();
                    ReauthorizeAccountDeletionCommand?.NotifyCanExecuteChanged();
                }
            }
        }

        public bool ShowSignInMethodsCard =>
            CurrentUser != null || LinkedIdentities.Count > 0 || HasRecoverableCloudDeviceState();

        public string CurrentAccountText => CurrentUser == null
            ? HasRecoverableCloudDeviceState()
                ? "Cloud sign-in needs attention."
                : "Not signed in to a cloud account."
            : string.IsNullOrWhiteSpace(CurrentUser.Email)
                ? CurrentUser.DisplayName
                : CurrentUser.Email;

        public string CloudIdentityDescription => UsesHostedSignIn
            ? "Kanban cloud sign-in and linked login methods."
            : "Your server account and sign-in methods.";

        public string DeleteAccountHeading => UsesHostedSignIn ? "Delete Kanban Tasker cloud account" : "Delete server account";
        public string DeleteAccountDescription => UsesHostedSignIn
            ? "Delete your Kanban cloud account and cloud data. Local data and OneDrive backup packages are not deleted."
            : "Delete your account and data on this server. Local data and OneDrive backup packages are not deleted.";

        public string CloudAccountDescription => CurrentUser == null
            ? HasRecoverableCloudDeviceState()
                ? "This device is in cloud mode. Sign in again, or sign out to return this device to local data."
                : "Sign in when you want to use cloud sync."
            : !UsesHostedSignIn ? "Signed in to your server."
            : "Signed in for Kanban cloud sync. This is separate from Microsoft To Do and OneDrive.";

        public bool CanSignOutCloudAccount => !IsBillingBusy && (CurrentUser != null || HasRecoverableCloudDeviceState());

        public bool ShowAccountDeletionCard => CurrentUser != null;

        public bool CanDeleteCloudAccount => CurrentUser != null && !IsBillingBusy && !HasPendingAccountDeletion;

        public bool CanSaveCloudBeforeAccountDeletion => CurrentUser != null && _dataModeService.IsCloudMode;

        public bool HasMicrosoftIdentity => HasIdentityProvider("microsoft");

        public bool HasAppleIdentity => HasIdentityProvider("apple");

        public bool HasGoogleIdentity => HasIdentityProvider("google");

        public bool ShowLinkMicrosoftIdentity => HasMicrosoftProvider && CurrentUser != null;

        public bool ShowLinkAppleIdentity => HasAppleProvider && CurrentUser != null;

        public bool ShowLinkGoogleIdentity => HasGoogleProvider && CurrentUser != null;

        public string BillingEmailText
        {
            get => _billingEmailText;
            private set => SetProperty(ref _billingEmailText, value);
        }

        public string BillingEmailStatus
        {
            get => _billingEmailStatus;
            private set
            {
                if (SetProperty(ref _billingEmailStatus, value))
                {
                    OnPropertyChanged(nameof(HasBillingEmailStatus));
                }
            }
        }

        public bool HasBillingEmailStatus => !string.IsNullOrWhiteSpace(BillingEmailStatus);

        public bool CanChangeBillingEmail => CurrentUser != null && VerifiedBillingEmailOptions.Count > 0 && !IsBillingBusy;

        public bool CanUnlinkIdentity =>
            !IsBillingBusy && LinkedIdentityItems.Count > 1 && LinkedIdentityItems.Any(item => item.CanVerifyRemoval);

        // A disabled provider can still be removed. The method that remains must
        // be usable on this installation, even after a provider was turned off.
        public IEnumerable<UserIdentityDisplayItem> GetUnlinkVerifiers(UserIdentityDisplayItem target) =>
            LinkedIdentityItems.Any(item => item.Id == target.Id)
                ? LinkedIdentityItems.Where(item => item.Id != target.Id && item.CanVerifyRemoval)
                : Enumerable.Empty<UserIdentityDisplayItem>();

        private bool IsVerificationProviderEnabled(string provider) =>
            provider.Equals("microsoft", StringComparison.OrdinalIgnoreCase) ? HasMicrosoftProvider :
            provider.Equals("google", StringComparison.OrdinalIgnoreCase) ? HasGoogleProvider :
            provider.Equals("apple", StringComparison.OrdinalIgnoreCase) && HasAppleProvider;

        public string IdentityStatus
        {
            get => _identityStatus;
            private set
            {
                if (SetProperty(ref _identityStatus, value))
                {
                    IdentityStatusSeverity = GetIdentityStatusSeverity(value);
                    RefreshIdentityInfoBarVisibility();
                }
            }
        }

        public bool HasIdentityStatus => ShowIdentityInfoBar;

        public bool IsIdentityOperationInProgress
        {
            get => _isIdentityOperationInProgress;
            private set
            {
                if (SetProperty(ref _isIdentityOperationInProgress, value))
                {
                    OnPropertyChanged(nameof(IsIdentityStatusDismissible));
                }
            }
        }

        public string IdentityOperationText
        {
            get => _identityOperationText;
            private set => SetProperty(ref _identityOperationText, value);
        }

        public bool ShowIdentityInfoBar
        {
            get => _showIdentityInfoBar;
            private set
            {
                if (SetProperty(ref _showIdentityInfoBar, value))
                {
                    OnPropertyChanged(nameof(HasIdentityStatus));
                }
            }
        }

        public string IdentityStatusSeverity
        {
            get => _identityStatusSeverity;
            private set
            {
                if (SetProperty(ref _identityStatusSeverity, value))
                {
                    OnPropertyChanged(nameof(IsIdentityStatusDismissible));
                }
            }
        }

        public string WorkspaceDataModeStatus
        {
            get => _workspaceDataModeStatus;
            private set => SetProperty(ref _workspaceDataModeStatus, value);
        }

        public string CloudMigrationStatus
        {
            get => _cloudMigrationStatus;
            private set => SetProperty(ref _cloudMigrationStatus, value);
        }

        public string CloudMigrationActionTitle
        {
            get => _cloudMigrationActionTitle;
            private set
            {
                if (SetProperty(ref _cloudMigrationActionTitle, value))
                {
                    OnPropertyChanged(nameof(IsCloudMigrationInfoDismissible));
                }
            }
        }

        public bool ShowCloudMigrationInfoBar
        {
            get => _showCloudMigrationInfoBar;
            private set => SetProperty(ref _showCloudMigrationInfoBar, value);
        }

        public bool IsCloudMigrationInfoDismissible =>
            CloudMigrationActionTitle.Equals("Cloud workspace active", StringComparison.OrdinalIgnoreCase);

        public bool IsIdentityStatusDismissible =>
            !IsIdentityOperationInProgress
            &&
            IdentityStatusSeverity is "Success" or "Informational"
            && !IdentityStatus.StartsWith("Opening ", StringComparison.OrdinalIgnoreCase)
            && !IdentityStatus.StartsWith("Updating ", StringComparison.OrdinalIgnoreCase)
            && !IdentityStatus.StartsWith("Signing out", StringComparison.OrdinalIgnoreCase);

        public string MoveWorkspaceToCloudButtonText
        {
            get => _moveWorkspaceToCloudButtonText;
            private set => SetProperty(ref _moveWorkspaceToCloudButtonText, value);
        }

        public bool IsCloudDataMode => _dataModeService.IsCloudMode;

        public bool ShowLocalDueNotificationsCard => !_dataModeService.IsCloudMode;

        public bool IsCloudWorkspaceTransitionRunning { get; private set; }

        private bool _isAccountRemovalRunning;

        public bool IsBillingBusy
        {
            get => _isBillingBusy;
            private set
            {
                // Session invalidation clears protected display immediately, but must
                // not release account actions while deletion/sign-out is still awaiting I/O.
                if (!value && _isAccountRemovalRunning) return;
                if (SetProperty(ref _isBillingBusy, value))
                {
                    OnPropertyChanged(nameof(ShowSignInMethodsCard));
                    OnPropertyChanged(nameof(ShowCloudSignIn));
                    NotifySignInVisibility();
                    OnPropertyChanged(nameof(ShowCloudSignInProgress));
                    OnPropertyChanged(nameof(CurrentAccountText));
                    OnPropertyChanged(nameof(CloudAccountDescription));
                    OnPropertyChanged(nameof(CanSignOutCloudAccount));
                    OnPropertyChanged(nameof(CanChangeBillingEmail));
                    OnPropertyChanged(nameof(CanUnlinkIdentity));
                    OnPropertyChanged(nameof(CanDeleteCloudAccount));
                    OnPropertyChanged(nameof(CanSaveCloudBeforeAccountDeletion));
                    OnPropertyChanged(nameof(CanMoveLocalWorkspaceToCloud));
                    OnPropertyChanged(nameof(CanUseCloudWorkspace));
                    OnPropertyChanged(nameof(CanSaveCloudWorkspacesLocally));
                    OnPropertyChanged(nameof(ShowBillingResolvingCard));
                    OnPropertyChanged(nameof(ShowCloudBillingDetailsResolvingCard));
                    OnPropertyChanged(nameof(ShowLocalBillingCard));
                    RefreshBillingCommands();
                }
            }
        }

        public bool ShowBillingManagement
        {
            get => _showBillingManagement;
            private set
            {
                if (SetProperty(ref _showBillingManagement, value))
                {
                    RefreshBillingCommands();
                }
            }
        }

        public bool ShowSubscriptionPlans
        {
            get => _showSubscriptionPlans;
            private set => SetProperty(ref _showSubscriptionPlans, value);
        }

        public bool ShowCloudPlanComparison
        {
            get => _showCloudPlanComparison;
            private set
            {
                if (SetProperty(ref _showCloudPlanComparison, value))
                {
                    OnPropertyChanged(nameof(ShowPlanComparison));
                    OnPropertyChanged(nameof(ShowServerPlans));
                }
            }
        }

        public bool ShowCreditPacks
        {
            get => _showCreditPacks;
            private set => SetProperty(ref _showCreditPacks, value);
        }

        public bool CanPurchaseAiCreditPacks
        {
            get => _canPurchaseAiCreditPacks && IsCreditRegionAvailable;
            private set => SetProperty(ref _canPurchaseAiCreditPacks, value);
        }

        public string AiCreditPackStatus
        {
            get => IsCreditRegionAvailable ? _aiCreditPackStatus : CreditRegionNotice;
            private set
            {
                if (SetProperty(ref _aiCreditPackStatus, value))
                {
                    OnPropertyChanged(nameof(ShowAiCreditPackStatus));
                }
            }
        }

        public bool ShowAiCreditPackStatus => !string.IsNullOrWhiteSpace(AiCreditPackStatus);

        public bool ShowSetUpCloudWorkspace
        {
            get => _showSetUpCloudWorkspace;
            private set
            {
                if (SetProperty(ref _showSetUpCloudWorkspace, value))
                {
                    OnPropertyChanged(nameof(CanMoveLocalWorkspaceToCloud));
                    RefreshBillingCommands();
                }
            }
        }

        public bool CanMoveLocalWorkspaceToCloud => ShowSetUpCloudWorkspace && !IsBillingBusy;
        public bool CanUseCloudWorkspace => ShowUseCloudWorkspace && !IsBillingBusy;
        public bool CanSaveCloudWorkspacesLocally => ShowSaveCloudWorkspacesLocally && !IsBillingBusy;

        public bool ShowUseCloudWorkspace
        {
            get => _showUseCloudWorkspace;
            private set
            {
                if (SetProperty(ref _showUseCloudWorkspace, value))
                {
                    OnPropertyChanged(nameof(CanUseCloudWorkspace));
                    RefreshBillingCommands();
                }
            }
        }

        public bool ShowSaveCloudWorkspacesLocally
        {
            get => _showSaveCloudWorkspacesLocally;
            private set
            {
                if (SetProperty(ref _showSaveCloudWorkspacesLocally, value))
                {
                    OnPropertyChanged(nameof(CanSaveCloudWorkspacesLocally));
                    RefreshBillingCommands();
                }
            }
        }

        public SettingsBillingPresentationMode BillingPresentationMode
        {
            get => _billingPresentationMode;
            private set
            {
                if (SetProperty(ref _billingPresentationMode, value))
                {
                    NotifySectionAvailabilityChanged();
                    OnPropertyChanged(nameof(ShowLocalBillingCard));
                    OnPropertyChanged(nameof(ShowCloudOpenBillingCard));
                    OnPropertyChanged(nameof(ShowLockedBillingCard));
                    OnPropertyChanged(nameof(ShowActiveBillingCard));
                    OnPropertyChanged(nameof(ShowEnvironmentAccessDeniedCard));
                    OnPropertyChanged(nameof(ShowUnavailableBillingCard));
                    OnPropertyChanged(nameof(ShowBillingResolvingCard));
                    OnPropertyChanged(nameof(ShowCloudBillingDetailsResolvingCard));
                    OnPropertyChanged(nameof(ShowCloudSignIn));
                    NotifySignInVisibility();
                    OnPropertyChanged(nameof(ShowCloudSignInProgress));
                    OnPropertyChanged(nameof(ShowWorkspaceDataModeCard));
                    OnPropertyChanged(nameof(WorkspaceDataModeDescription));
                    OnPropertyChanged(nameof(BillingActionSeverity));
                }
            }
        }

        public bool ShowKeepLocalWorkspace
        {
            get => _showKeepLocalWorkspace;
            private set
            {
                if (SetProperty(ref _showKeepLocalWorkspace, value))
                {
                    RefreshBillingCommands();
                }
            }
        }

        public bool IsCloudWorkspaceEnabled => _configuration.GetValue("CloudWorkspace:Enabled", true);

        public bool ShowWorkspaceDataModeCard => IsCloudWorkspaceEnabled || _dataModeService.IsCloudMode;

        public string CloudBillingSectionTitle => IsCloudWorkspaceEnabled
            ? "Cloud sync and billing"
            : "Workspace mode";

        public string LocalWorkspaceCloudDescription => IsCloudWorkspaceEnabled
            ? "Boards, lists, tasks, reminders, and local AI stay on this device. Cloud sync is optional."
            : "Boards, lists, tasks, reminders, and local AI stay on this device.";

        public string WorkspaceDataModeDescription
        {
            get
            {
                if (IsCloudAccountResolving)
                {
                    return CurrentUser == null
                        ? "Checking for a cloud account and available workspace access."
                        : "Finishing sign-in and checking authoritative cloud workspace access.";
                }

                if (!IsCloudWorkspaceEnabled && !_dataModeService.IsCloudMode)
                {
                    return "This build is configured for local workspaces only.";
                }

                if (_dataModeService.IsCloudMode)
                {
                    return BillingPresentationMode == SettingsBillingPresentationMode.Locked
                        ? "Cloud access has ended. Choose whether to renew cloud access or move this device to local mode."
                        : !UsesHostedSignIn ? "This device is using your server's data. Switch to local mode to use a local copy of your workspaces."
                        : "This device is using Kanban cloud data. Move this device to local mode only if you want this device to use a local copy of your cloud workspaces instead.";
                }

                var hasCloudAccess = HasUsableCloudWorkspaceAccess();
                if (hasCloudAccess && !HasVerifiedCloudCatalog)
                {
                    return $"You are signed in, but your cloud workspaces could not be verified. This device is still using local data. Refresh {RefreshTarget} before choosing how to continue.";
                }
                if (hasCloudAccess && HasCompletedCloudMigration && !HasExistingCloudWorkspaces)
                {
                    return $"No active cloud workspaces were found for this account. Check your account or cloud workspaces on the web, then refresh {RefreshTarget}. Local data is unchanged.";
                }
                if (hasCloudAccess && HasKeptLocalWorkspace)
                {
                    return "You are signed in, but this device is using local data. Local changes are not uploaded to your cloud account.";
                }

                if (hasCloudAccess && HasExistingCloudWorkspaces)
                {
                    return "This device is using local workspace data. Use cloud workspace to open your existing cloud boards and tasks. Local data stays on this device and is not uploaded or merged.";
                }

                if (hasCloudAccess)
                {
                    if (!UsesHostedSignIn)
                        return "Your server is ready. Move your local workspaces to the server or continue using local data.";

                    return "Your cloud access is ready. Move this device's local workspace to Kanban cloud to use it on web and other devices. You can keep using local mode until you move it.";
                }

                if (!UsesHostedSignIn)
                    return "Sign in to your server to check workspace access. Your local data stays on this device.";

                return "Kanban Tasker starts local-first. Sign in for Free Cloud with 3 boards and 75 tasks total. Personal adds unlimited boards and tasks, attachments, and hosted AI.";
            }
        }

        public bool ShowBillingResolvingCard => IsCloudAccountResolving && CurrentUser == null;

        public bool ShowCancelCloudSignIn =>
            _isInteractiveCloudSignInPending
            && IsCloudAccountResolving;

        public bool ShowCloudBillingDetailsResolvingCard => IsCloudAccountResolving && CurrentUser != null && ShowCommerce;

        public bool ShowLocalBillingCard =>
            BillingPresentationMode == SettingsBillingPresentationMode.Local
            && CurrentUser == null
            && !_dataModeService.IsCloudMode
            && !IsCloudAccountResolving
            && !ShowBillingResolvingCard;

        public bool ShowCloudOpenBillingCard => BillingPresentationMode == SettingsBillingPresentationMode.CloudOpen;

        public bool ShowLockedBillingCard => BillingPresentationMode == SettingsBillingPresentationMode.Locked;

        public bool ShowActiveBillingCard => BillingPresentationMode == SettingsBillingPresentationMode.Active;

        public bool ShowEnvironmentAccessDeniedCard =>
            BillingPresentationMode == SettingsBillingPresentationMode.EnvironmentAccessDenied;

        public bool ShowUnavailableBillingCard => !HasPendingAccountDeletion && BillingTitle != "Account deletion"
            && BillingPresentationMode == SettingsBillingPresentationMode.Unavailable;

        public bool ShowPlanPlaceholder => ShowCommerce && !ShowSignedOutPlanPreview && !ShowCloudOpenBillingCard && !ShowLockedBillingCard
            && !ShowActiveBillingCard && !ShowUnavailableBillingCard
            && !ShowCloudBillingDetailsResolvingCard;
        public bool ShowUsagePlaceholder => ShowCommerce && !ShowActiveBillingCard;
        public bool ShowPlaceholderSignInAction => CurrentUser == null && !IsCloudAccountResolving
            && IsCloudWorkspaceEnabled && !ShowEnvironmentAccessDeniedCard && !_isKnownOpenBackend;
        public bool ShowUsagePlanStatusAction => CurrentUser != null && !IsCloudAccountResolving
            && IsCloudWorkspaceEnabled && !ShowCloudOpenBillingCard && !ShowActiveBillingCard && !ShowEnvironmentAccessDeniedCard;
        public string PlanPlaceholderTitle => IsCloudAccountResolving ? "Checking cloud plan"
            : ShowEnvironmentAccessDeniedCard ? "Plan unavailable in this environment"
            : _isKnownOpenBackend ? "Billing disabled"
            : IsCloudWorkspaceEnabled ? "Cloud plans are optional" : "Local mode";
        public string PlanPlaceholderDescription => IsCloudAccountResolving
            ? "Your account is being checked. Plan details will appear here when it is ready."
            : ShowEnvironmentAccessDeniedCard ? "This environment is restricted to approved testers. Review your account access in Account; upgrading does not grant access to this environment. Local data stays on this device."
            : _isKnownOpenBackend ? "Billing is disabled on this backend. Cloud plan purchases are not available here."
            : !IsCloudWorkspaceEnabled ? "Cloud plans are not enabled for this installation. You can keep using local features."
            : CurrentUser == null && !UsesHostedSignIn ? "Sign in to check your server’s plan and access limits."
            : CurrentUser == null ? "Sign in to view your cloud plan. Free Cloud is included; upgrading is optional. Signing in does not move your local data."
            : "Cloud plan information will appear after access is verified. You can keep using local data.";
        public string UsagePlaceholderTitle => IsCloudAccountResolving ? "Checking cloud usage"
            : ShowEnvironmentAccessDeniedCard ? "Usage unavailable in this environment"
            : CurrentUser == null ? "Cloud usage" : "Usage unavailable";
        public string UsagePlaceholderDescription => IsCloudAccountResolving
            ? "Storage and AI-credit details will appear after your account and plan are checked."
            : ShowEnvironmentAccessDeniedCard ? "Cloud storage and AI-credit usage cannot be shown without access to this environment. Review your account access in Account."
            : !IsCloudWorkspaceEnabled ? "Cloud storage and hosted AI-credit usage are not available in this installation. Local data stays on this device."
            : _isKnownOpenBackend ? "Cloud storage and AI-credit usage are not shown while Billing is disabled on this backend."
            : CurrentUser == null ? "Sign in to view cloud storage and AI-credit usage. Local data is not counted as cloud usage."
            : ShowCloudOpenBillingCard ? "Cloud storage and AI-credit usage are not shown while Billing is disabled on this backend."
            : "Current usage could not be verified. Check your plan status and refresh before relying on cloud limits or balances.";

        private void NotifySectionAvailabilityChanged()
        {
            OnPropertyChanged(nameof(ShowSignedOutPlanPreview));
            OnPropertyChanged(nameof(ShowPlanComparison));
            OnPropertyChanged(nameof(ShowServerPlans));
            OnPropertyChanged(nameof(ShowCommerce));
            OnPropertyChanged(nameof(AiCreditPackStatus));
            OnPropertyChanged(nameof(ShowWorkspaceStorage));
            OnPropertyChanged(nameof(ShowUsageStorage));
            OnPropertyChanged(nameof(ShowPendingPaymentNotice));
            OnPropertyChanged(nameof(ShowHostedPlanAction));
            OnPropertyChanged(nameof(AccountTitle));
            OnPropertyChanged(nameof(DisplayedPlanComparisonPlans));
            OnPropertyChanged(nameof(PlanComparisonDescription));
            OnPropertyChanged(nameof(ShowPlanPlaceholder));
            OnPropertyChanged(nameof(ShowUsagePlaceholder));
            OnPropertyChanged(nameof(ShowPlaceholderSignInAction));
            OnPropertyChanged(nameof(ShowUsagePlanStatusAction));
            OnPropertyChanged(nameof(PlanPlaceholderTitle));
            OnPropertyChanged(nameof(PlanPlaceholderDescription));
            OnPropertyChanged(nameof(UsagePlaceholderTitle));
            OnPropertyChanged(nameof(UsagePlaceholderDescription));
        }

        public bool ShowCloudSignIn => CanSignInCloudWorkspace();
        public bool UsesHostedSignIn { get; }
        public bool ShowHostedSignIn => UsesHostedSignIn && ShowCloudSignIn;
        public bool UsesOidc { get; }
        public bool HasMicrosoftProvider { get; }
        public bool HasAppleProvider { get; }
        public bool HasGoogleProvider { get; }
        public bool HasBrowserProvider => UsesOidc || HasGoogleProvider;
        public bool ShowMicrosoftSignIn => HasMicrosoftProvider && ShowCloudSignIn;
        public bool ShowAppleSignIn => HasAppleProvider && ShowCloudSignIn;
        public bool ShowBrowserSignIn => HasBrowserProvider && ShowCloudSignIn;

        private void NotifySignInVisibility()
        {
            OnPropertyChanged(nameof(ShowHostedSignIn));
            OnPropertyChanged(nameof(ShowMicrosoftSignIn));
            OnPropertyChanged(nameof(ShowAppleSignIn));
            OnPropertyChanged(nameof(ShowBrowserSignIn));
        }
        public string BrowserSignInText => HasGoogleProvider ? "Continue with Google" : "Continue with single sign-on";

        public bool ShowCloudSignInProgress =>
            IsBillingBusy
            && CanShowCloudSignInArea()
            && BillingActionMessage.StartsWith("Opening ", StringComparison.OrdinalIgnoreCase);

        public string CloudSignInProgressText =>
            BillingActionMessage.StartsWith("Opening Microsoft", StringComparison.OrdinalIgnoreCase)
                ? "Opening Microsoft sign-in..."
                : BillingActionMessage.StartsWith("Opening Apple", StringComparison.OrdinalIgnoreCase)
                    ? "Opening Apple sign-in..."
                    : "Opening cloud sign-in...";

        public bool ShowCloudBackendDiagnostics =>
            _isBackendUnavailable && _configuration.GetValue("CloudWorkspace:ShowBackendDiagnostics", false);

        public string CloudSignInButtonText =>
            HasCloudSetupStarted || HasCloudAccessReady || HasCompletedCloudMigration ? "Sign in again" : "Set up cloud sync";

        public string MicrosoftCloudSignInButtonText =>
            HasCloudSetupStarted || HasCloudAccessReady || HasCompletedCloudMigration ? "Continue with Microsoft" : "Set up with Microsoft";

        public string AppleCloudSignInButtonText =>
            HasCloudSetupStarted || HasCloudAccessReady || HasCompletedCloudMigration ? "Continue with Apple" : "Set up with Apple";

        private bool HasCloudSetupStarted =>
            !string.IsNullOrWhiteSpace(_settings.Get(CloudSetupStartedAtSetting, string.Empty));

        private bool HasCloudCheckoutStarted =>
            !string.IsNullOrWhiteSpace(_settings.Get(CloudCheckoutStartedAtSetting, string.Empty));

        private bool HasCloudAccessReady =>
            !string.IsNullOrWhiteSpace(_settings.Get(CloudAccessReadyAtSetting, string.Empty));

        private bool HasCompletedCloudMigration =>
            CurrentUser is not null && _cloudMigrationRecoveryUserId == CurrentUser.Id &&
            _cloudMigrationRecovery.State == CloudMigrationRecoveryState.Completed;

        private bool HasKeptLocalWorkspace =>
            !string.IsNullOrWhiteSpace(_settings.Get(CloudKeepLocalAcknowledgedAtSetting, string.Empty));

        private bool IsCloudBillingContext =>
            CurrentUser != null
            || _dataModeService.IsCloudMode
            || HasCloudSetupStarted
            || HasCloudAccessReady
            || HasCompletedCloudMigration
            || _hasCloudWorkspaceAccessFromSnapshot;

        private bool ShouldRefreshCloudBilling =>
            IsCloudWorkspaceEnabled
            && CurrentUser != null;

        public string CloudBackendUrl => BackendAddressResolver.Resolve(
            _configuration["Backend:BaseUrl"],
            _configuration.GetValue("Backend:UseHttpsForLocalApi", false));

        private Task? _initialization;

        public Task EnsureInitializedAsync() => _hasInitialized
            ? _initialization ?? Task.CompletedTask
            : InitializeAsync();

        public Task InitializeAsync(bool forceBillingRefresh = true)
        {
            if (_dataModeService.IsLocalOnly) return Task.CompletedTask;
            CaptureUiContextAndApplyDeferredInvalidation();
            if (_initialization is { IsCompleted: false }) return _initialization;
            if (IsBillingBusy) return Task.CompletedTask;
            return _initialization = InitializeCoreAsync(forceBillingRefresh);
        }

        private void CaptureUiContextAndApplyDeferredInvalidation()
        {
            (long Generation, BackendSessionChangeReason Reason)? pending;
            SynchronizationContext? context;
            lock (_cloudAuthenticationOperationLock)
            {
                _uiContext ??= SynchronizationContext.Current;
                context = _uiContext;
                if (context is null) return;
                pending = _deferredSessionInvalidation;
                _deferredSessionInvalidation = null;
            }
            if (pending is not { } invalidation) return;
            if (context != SynchronizationContext.Current)
                context.Post(_ => ApplySessionInvalidation(invalidation.Generation, invalidation.Reason), null);
            else ApplySessionInvalidation(invalidation.Generation, invalidation.Reason);
        }

        private async Task InitializeCoreAsync(bool forceBillingRefresh)
        {
            if (IsCloudWorkspaceTransitionRunning) return;
            var generation = _cloudAuthenticationGeneration;
            IsCloudAccountResolving = true;
            try
            {
                if (await RecoverDeletionOnEntryAsync()) return;
                if (_hasInitialized)
                {
                    await RefreshCurrentUserAsync();
                    if (generation != _cloudAuthenticationGeneration) return;
                    if (ShouldRefreshCloudBilling)
                    {
                        await RefreshBillingStatusAsync(forceBillingRefresh);
                    }

                    ApplyPendingAppleAuthReturnStatus();
                    return;
                }

                _hasInitialized = true;
                await RefreshCurrentUserAsync();
                if (generation != _cloudAuthenticationGeneration) return;
                if (ShouldRefreshCloudBilling && HasCloudAccessReady)
                {
                    TryApplyLastKnownCloudBillingSnapshot("Showing last known cloud billing. Refreshing...");
                }

                await RefreshBillingStatusAsync(forceBillingRefresh);
                ApplyPendingAppleAuthReturnStatus();
            }
            finally
            {
                if (generation == _cloudAuthenticationGeneration) IsCloudAccountResolving = false;
            }
        }

        public bool IsCloudAccountResolving
        {
            get => _isCloudAccountResolving;
            private set
            {
                if (SetProperty(ref _isCloudAccountResolving, value))
                {
                    NotifySectionAvailabilityChanged();
                    OnPropertyChanged(nameof(PlanSummary));
                    OnPropertyChanged(nameof(ShowBillingResolvingCard));
                    OnPropertyChanged(nameof(ShowCloudBillingDetailsResolvingCard));
                    OnPropertyChanged(nameof(ShowLocalBillingCard));
                    OnPropertyChanged(nameof(ShowCloudSignIn));
                    NotifySignInVisibility();
                    OnPropertyChanged(nameof(WorkspaceDataModeDescription));
                    NotifyCloudSignInCancellationChanged();
                    RefreshWorkspaceDataModeStatus();
                }
            }
        }

        private bool CanShowCloudSignInArea() =>
            IsCloudWorkspaceEnabled
            && (CurrentUser == null || _isCloudSignInRequired)
            && !_isBackendUnavailable;

        private bool HasMicrosoftCloudSignInConfiguration =>
            !string.IsNullOrWhiteSpace(_configuration["Graph:ClientId"])
            && (_configuration.GetSection("Backend:Scopes").Get<string[]>()?.Length ?? 0) > 0;

        private bool CanSignInCloudWorkspace() =>
            CanShowCloudSignInArea()
            && !IsBillingBusy
            && !IsCloudAccountResolving;

        private void RefreshWorkspaceDataModeStatus()
        {
            OnPropertyChanged(nameof(IsCloudDataMode));
            OnPropertyChanged(nameof(ShowLocalDueNotificationsCard));
            var isCloudMode = _dataModeService.IsCloudMode;
            var hasCloudAccess = HasUsableCloudWorkspaceAccess();
            var keptLocal = HasKeptLocalWorkspace;
            var hasCompletedCloudMigration = HasCompletedCloudMigration;
            var completedAt = _settings.Get("CloudMigration.CompletedAt", string.Empty);
            var isCloudAccessEnded = isCloudMode && BillingPresentationMode == SettingsBillingPresentationMode.Locked;

            MoveWorkspaceToCloudButtonText = HasPendingCloudMigration ? "Resume cloud move" : "Move local workspace to cloud";
            RefreshCloudWorkspaceActions();

            if (IsCloudAccountResolving)
            {
                WorkspaceDataModeStatus = CurrentUser == null ? "Checking cloud workspace" : "Finishing cloud sign-in";
                CloudMigrationActionTitle = WorkspaceDataModeStatus;
                CloudMigrationStatus = CurrentUser == null
                    ? "Checking for a signed-in cloud account and available workspace access."
                    : "Your account is connected. Verifying plan access and loading the cloud workspace state.";
            }
            else if (isCloudAccessEnded)
            {
                WorkspaceDataModeStatus = "Cloud access ended";
                CloudMigrationActionTitle = "Cloud access ended";
                CloudMigrationStatus = "Renew your subscription to keep syncing, or save the latest cloud workspace data to this device and continue locally.";
            }
            else if (isCloudMode)
            {
                WorkspaceDataModeStatus = "Cloud workspace active";
                CloudMigrationActionTitle = "Cloud workspace active";
                CloudMigrationStatus = DateTimeOffset.TryParse(completedAt, out var completed)
                    ? $"Cloud setup completed {completed.LocalDateTime:g}. This device is using cloud boards and tasks. You can move this device to local mode without deleting cloud data."
                    : "This device is using cloud boards and tasks. You can move this device to local mode without deleting cloud data.";
            }
            else if (!IsCloudWorkspaceEnabled)
            {
                WorkspaceDataModeStatus = "Local workspace active";
                CloudMigrationActionTitle = "Local workspace active";
                CloudMigrationStatus = "Cloud sync is not enabled in this build. Your workspace stays on this device.";
            }
            else if (hasCloudAccess && !HasVerifiedCloudCatalog)
            {
                WorkspaceDataModeStatus = "Signed in — using local data";
                CloudMigrationActionTitle = "Cloud workspace check needed";
                CloudMigrationStatus = $"Your work is still stored only on this device. Refresh {RefreshTarget} to check your cloud workspaces before choosing how to continue.";
            }
            else if (hasCloudAccess && hasCompletedCloudMigration && !HasExistingCloudWorkspaces)
            {
                WorkspaceDataModeStatus = "No active cloud workspace";
                CloudMigrationActionTitle = "This device is still local";
                CloudMigrationStatus = $"No active cloud workspaces were found for this account. Your local data is unchanged. Check the signed-in account or your cloud workspaces on the web, then refresh {RefreshTarget} here.";
            }
            else if (hasCloudAccess && keptLocal)
            {
                WorkspaceDataModeStatus = "Local workspace active";
                CloudMigrationActionTitle = "This workspace is local";
                CloudMigrationStatus = HasExistingCloudWorkspaces
                    ? "You chose to stay local. Changes on this device are not uploaded. Choose Use cloud workspace below when you want to open your existing cloud workspaces."
                    : "You chose to stay local. Your work is stored only on this device. Choose Move local workspace to cloud below when you are ready to upload it.";
            }
            else if (hasCloudAccess && HasExistingCloudWorkspaces)
            {
                WorkspaceDataModeStatus = "Cloud workspace available";
                CloudMigrationActionTitle = "Cloud workspace available";
                CloudMigrationStatus = "Using the cloud workspace loads your existing cloud boards and tasks on this device. Local data stays on this device and is not uploaded or merged into cloud.";
            }
            else if (hasCloudAccess)
            {
                WorkspaceDataModeStatus = "Cloud sync is ready";
                CloudMigrationActionTitle = "Cloud sync is ready";
                CloudMigrationStatus = "You are signed in, but your work is still stored only on this device. Choose Move local workspace to cloud below to upload it, or keep using local mode.";
            }
            else if (CanUseCheckout && HasCloudCheckoutStarted)
            {
                WorkspaceDataModeStatus = "Finish cloud setup";
                CloudMigrationActionTitle = "Finish cloud setup";
                CloudMigrationStatus = "Cloud setup has started. Complete checkout in the browser, then return here or refresh billing.";
            }
            else
            {
                WorkspaceDataModeStatus = "Local workspace active";
                CloudMigrationActionTitle = "Local workspace active";
                CloudMigrationStatus = "Boards, lists, tasks, and local AI stay on this device. Set up cloud sync when you want web/mobile access and hosted AI.";
            }

            RefreshCloudMigrationInfoBarVisibility();
            OnPropertyChanged(nameof(WorkspaceDataModeDescription));
            OnPropertyChanged(nameof(ShowWorkspaceDataModeCard));
            OnPropertyChanged(nameof(ShowCloudSignIn));
            NotifySignInVisibility();
            OnPropertyChanged(nameof(ShowCloudSignInProgress));
            OnPropertyChanged(nameof(ShowBillingResolvingCard));
            OnPropertyChanged(nameof(ShowCloudBillingDetailsResolvingCard));
            OnPropertyChanged(nameof(ShowLocalBillingCard));
            RefreshCloudAccountState();
        }

        private void RefreshCloudWorkspaceActions()
        {
            LocalSaveRecovery = _cloudToLocalOffboardingService.GetLocalRecovery();
            OnPropertyChanged(nameof(LocalSaveRecovery));
            OnPropertyChanged(nameof(HasLocalSaveRecovery));
            if (IsCloudAccountResolving)
            {
                ShowSetUpCloudWorkspace = false;
                ShowUseCloudWorkspace = false;
                ShowKeepLocalWorkspace = false;
                ShowSaveCloudWorkspacesLocally = false;
                return;
            }

            var isCloudMode = _dataModeService.IsCloudMode;
            var hasSignedInUser = CurrentUser != null;
            var hasCompletedCloudMigration = HasCompletedCloudMigration;
            var hasUsableCloudAccess = HasUsableCloudWorkspaceAccess();
            var canShowLocalCloudAction = !isCloudMode
                && IsCloudWorkspaceEnabled
                && hasSignedInUser
                && hasUsableCloudAccess
                && HasVerifiedCloudCatalog;

            ShowSetUpCloudWorkspace = HasPendingCloudMigration && hasSignedInUser && hasUsableCloudAccess
                || canShowLocalCloudAction && !hasCompletedCloudMigration && !HasNonReusableCloudWorkspaces
                    && _cloudMigrationRecovery.State == CloudMigrationRecoveryState.None;
            ShowUseCloudWorkspace = canShowLocalCloudAction && HasExistingCloudWorkspaces && !HasPendingCloudMigration;
            ShowKeepLocalWorkspace = false;
            ShowSaveCloudWorkspacesLocally = isCloudMode && hasSignedInUser;
        }

        private bool HasUsableCloudWorkspaceAccess()
        {
            return HasCloudAccessReady
                || _hasCloudWorkspaceAccessFromSnapshot
                || BillingPresentationMode is SettingsBillingPresentationMode.Active or SettingsBillingPresentationMode.CloudOpen;
        }

        private bool HasRecoverableCloudDeviceState()
        {
            return _dataModeService.IsCloudMode;
        }

        private void RefreshCloudAccountState()
        {
            OnPropertyChanged(nameof(ShowSignInMethodsCard));
            OnPropertyChanged(nameof(CurrentAccountText));
            OnPropertyChanged(nameof(CloudAccountDescription));
            OnPropertyChanged(nameof(CanSignOutCloudAccount));
            RefreshBillingCommands();
        }

        private bool HasVerifiedCloudCatalog => CurrentUser != null
            && _cloudWorkspaceCatalogUserId == CurrentUser.Id
            && _cloudWorkspaceCatalog?.IsAvailable == true;

        private bool HasExistingCloudWorkspaces => HasVerifiedCloudCatalog && _cloudWorkspaceCatalog!.Workspaces.Count > 0;

        private bool HasNonReusableCloudWorkspaces => HasExistingCloudWorkspaces
            && !_cloudWorkspaceCatalog!.CanReuseEmptyWorkspacesForImport;

        private CloudWorkspacePromptKind PreferredCloudWorkspacePromptKind => !HasPendingCloudMigration && HasNonReusableCloudWorkspaces
            ? CloudWorkspacePromptKind.UseExistingCloud : CloudWorkspacePromptKind.MoveLocalWorkspace;

        public CloudWorkspacePrompt? GetCloudWorkspacePrompt(CloudWorkspacePromptKind? requestedKind = null)
        {
            var kind = requestedKind ?? PreferredCloudWorkspacePromptKind;
            if (CurrentUser == null || IsCloudAccountResolving || IsBillingBusy ||
                !(kind == CloudWorkspacePromptKind.UseExistingCloud ? ShowUseCloudWorkspace : ShowSetUpCloudWorkspace))
            {
                return null;
            }

            return new(CurrentUser.Id, _cloudWorkspaceDiscoveryGeneration, kind);
        }

        public bool IsCloudWorkspacePromptCurrent(CloudWorkspacePrompt prompt) => prompt == GetCloudWorkspacePrompt(prompt.Kind);

        public async Task<string> GetCloudMigrationConfirmationAsync()
        {
            if (HasPendingCloudMigration) return _cloudMigrationRecovery.Message;
            var account = CaptureCloudAccountOperation();
            var userId = account?.AccountId;
            if (account is null) return "Sign in before checking cloud allowances. Nothing has been moved.";
            try
            {
                var analysis = await _localToCloudMigrationService.AnalyzeAsync();
                var snapshot = await _billingService.RefreshCloudAsync(true, account: new(account.AccountId, account.BackendGeneration));
                if (!IsCloudAccountOperationCurrent(account) || userId is null || !HasVerifiedCloudAccess(snapshot))
                    return "Cloud access could not be verified. Nothing has been moved. Refresh your account before continuing.";
                var counts = $"Your local data contains {analysis.WorkspaceCount:N0} workspaces, {analysis.BoardCount:N0} boards, {analysis.TaskCount:N0} counted tasks, {analysis.ListCount:N0} lists and {analysis.ListItemCount:N0} list items.";
                var reason = CloudMigrationPreflight.GetBlockReason(analysis, snapshot, ShowHostedPlanAction);
                if (reason is not null) return counts + " " + reason + " Nothing has been moved.";
                static string Limit(int? value) => value?.ToString("N0") ?? "unlimited";
                return counts + $" Verified cloud allowance: {Limit(snapshot.MaxWorkspaces)} workspaces, {Limit(snapshot.MaxBoards)} boards and {Limit(snapshot.MaxTasks)} tasks total. "
                    + $"{analysis.AttachmentCount:N0} attachments were found in the workspaces being preserved; all required files in the preserved snapshot will be checked before uploading. Completed tasks count until archived. Limits are checked again before transfer.";
            }
            catch (Exception)
            {
                return "Local counts or cloud allowances could not be verified. Nothing has been moved. Refresh and try again when the service is available.";
            }
        }

        private void ClearCloudWorkspaceDiscovery()
        {
            _cloudWorkspaceDiscoveryGeneration++;
            _cloudWorkspaceCatalog = null;
            _cloudWorkspaceCatalogUserId = null;
            _pendingCloudWorkspacePrompt = null;
        }

        private static bool HasVerifiedCloudAccess(ClientBillingSnapshot snapshot) =>
            snapshot.IsCloudStatus && snapshot.HasWorkspaceAccess &&
            snapshot.State is ClientBillingState.Active or ClientBillingState.CloudOpen;

        private async Task RefreshCloudWorkspaceDiscoveryAsync(ClientBillingSnapshot snapshot, CancellationToken cancellationToken = default, CloudAccountOperation? account = null)
        {
            account ??= CaptureCloudAccountOperation();
            if (!IsCloudAccountOperationCurrent(account)) return;
            if (CloudActionMessage == _discoveryFeedback) CloudActionMessage = string.Empty;
            _discoveryFeedback = string.Empty;
            ClearCloudWorkspaceDiscovery();
            if (CurrentUser is { } signedInUser)
            {
                var recoveryGeneration = _cloudWorkspaceDiscoveryGeneration;
                var recovery = await _localToCloudMigrationService.GetRecoveryAsync(signedInUser.Id, cancellationToken);
                if (!IsCloudAccountOperationCurrent(account) || recoveryGeneration != _cloudWorkspaceDiscoveryGeneration) return;
                _cloudMigrationRecovery = recovery;
                _cloudMigrationRecoveryUserId = signedInUser.Id;
                OnPropertyChanged(nameof(HasPendingCloudMigration));
                if (recovery.State is CloudMigrationRecoveryState.ResumeAvailable or CloudMigrationRecoveryState.DifferentOwner or CloudMigrationRecoveryState.RecoveryRequired)
                    CloudActionMessage = _discoveryFeedback = recovery.Message;
            }
            if (CurrentUser == null || _dataModeService.IsCloudMode || !IsCloudWorkspaceEnabled || !HasVerifiedCloudAccess(snapshot))
            {
                RefreshWorkspaceDataModeStatus();
                RefreshBillingCommands();
                return;
            }

            var userId = CurrentUser.Id;
            var generation = _cloudWorkspaceDiscoveryGeneration;
            WorkspaceCatalogLoadResult catalog;
            try
            {
                catalog = await _cloudWorkspaceDiscoveryService.LoadAsync(cancellationToken, new(account!.AccountId, account.BackendGeneration));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                catalog = WorkspaceCatalogLoadResult.Failure(WorkspaceCatalogState.Unavailable,
                    $"Cloud workspaces could not be checked. Your local data is unchanged. Refresh {RefreshTarget} to try again.");
            }

            if (!IsCloudAccountOperationCurrent(account) || generation != _cloudWorkspaceDiscoveryGeneration || _dataModeService.IsCloudMode)
            {
                return;
            }

            _cloudWorkspaceCatalog = catalog;
            _cloudWorkspaceCatalogUserId = userId;
            if (catalog.State == WorkspaceCatalogState.SignInRequired) _isCloudSignInRequired = true;
            if (!catalog.IsAvailable) CloudActionMessage = _discoveryFeedback = catalog.Message;
            RefreshWorkspaceDataModeStatus();
            RefreshBillingCommands();
        }

        private async Task RefreshBillingStatusAsync(bool forceRefresh = true)
        {
            if (IsBillingBusy)
            {
                return;
            }

            if (CurrentUser is null)
            {
                var signedOut = _dataModeService.IsCloudMode
                    ? UnverifiedCloudBilling(UsesHostedSignIn ? "Sign in again to refresh your cloud plan and workspace access." : "Sign in again to check your workspace access.") with { Title = "Sign in required" }
                    : ClientBillingSnapshot.LocalOpen();
                ApplyBillingSnapshot(signedOut, persistLastKnown: false);
                BillingActionMessage = _billingCheckoutReturnCoordinator.ConsumeStatusMessage()
                    ?? (_dataModeService.IsCloudMode ? signedOut.Message : string.Empty);
                return;
            }

            var userId = CurrentUser?.Id;
            var authenticationGeneration = _cloudAuthenticationGeneration;
            var account = CaptureCloudAccountOperation()!;
            var billingAccount = new ClientBillingAccountContext(userId, account.BackendGeneration);

            try
            {
                IsBillingBusy = true;
                BillingActionMessage = !UsesHostedSignIn ? "Refreshing access..." : ShouldRefreshCloudBilling
                    ? "Refreshing cloud billing..."
                    : "Refreshing billing...";
                if (UsesHostedSignIn && forceRefresh && ShouldRefreshCloudBilling)
                {
                    await _billingService.SyncLifecycleAsync(account: billingAccount);
                }

                var snapshot = ShouldRefreshCloudBilling
                    ? await _billingService.RefreshCloudAsync(forceRefresh, account: billingAccount)
                    : await _billingService.RefreshAsync(forceRefresh);
                if (!IsCloudAccountOperationCurrent(account))
                {
                    return;
                }
                if (!UsesHostedSignIn && forceRefresh && ShouldRefreshCloudBilling && snapshot.IndependentCheckoutConfigured)
                {
                    await _billingService.SyncLifecycleAsync(account: billingAccount);
                    if (!IsCloudAccountOperationCurrent(account)) return;
                    snapshot = await _billingService.RefreshCloudAsync(true, account: billingAccount);
                    if (!IsCloudAccountOperationCurrent(account)) return;
                }
                if (snapshot.State == ClientBillingState.Unavailable
                    && ShouldRefreshCloudBilling
                    && TryApplyLastKnownCloudBillingSnapshot())
                {
                    ApplyCloudRefreshFailureOverLastKnownBilling(snapshot);
                }
                else
                {
                    ApplyBillingSnapshot(snapshot);
                    BillingActionMessage = snapshot.State == ClientBillingState.Unavailable
                        ? BillingStatus
                        : _billingCheckoutReturnCoordinator.ConsumeStatusMessage() ?? string.Empty;
                }
                await RefreshCloudWorkspaceDiscoveryAsync(snapshot, account: account);
            }
            catch (ClientBillingAccountChangedException)
            {
                // A rejected owner is not a billing outage for the current account.
            }
            catch (Exception ex)
            {
                if (!IsCloudAccountOperationCurrent(account)) return;
                var failure = UnverifiedCloudBilling(FormatBillingError(ex));
                if (TryApplyLastKnownCloudBillingSnapshot()) ApplyCloudRefreshFailureOverLastKnownBilling(failure);
                else ApplyBillingSnapshot(failure, persistLastKnown: false);
                BillingActionMessage = UsesHostedSignIn ? failure.Message : BillingStatus;
            }
            finally
            {
                if (CurrentUser?.Id == userId && authenticationGeneration == _cloudAuthenticationGeneration)
                    IsBillingBusy = false;
            }
        }

        private async Task OpenBillingPortalAsync()
        {
            if (!CanUseCheckout || IsBillingBusy || !ShowBillingManagement) return;
            var account = CaptureCloudAccountOperation();
            if (account == null) return;
            var billingAccount = new ClientBillingAccountContext(account.AccountId, account.BackendGeneration);
            try
            {
                IsBillingBusy = true;
                var message = await _billingService.OpenPortalAsync(account: billingAccount);
                if (!IsCloudAccountOperationCurrent(account)) return;
                BillingActionMessage = message;
                if (ShowBillingManagement
                    && (BillingActionMessage.StartsWith("Billing portal opened", StringComparison.OrdinalIgnoreCase)
                        || BillingActionMessage.StartsWith("Billing portal is ready", StringComparison.OrdinalIgnoreCase)))
                {
                    _billingCheckoutReturnCoordinator.MarkPortalOpened();
                }
            }
            catch (ClientBillingAccountChangedException)
            {
                // Preserve feedback belonging to the current account/session.
            }
            catch (Exception ex)
            {
                if (IsCloudAccountOperationCurrent(account)) BillingActionMessage = FormatBillingError(ex);
            }
            finally
            {
                if (IsCloudAccountOperationCurrent(account)) IsBillingBusy = false;
            }
        }

        private async Task SignInCloudWorkspaceAsync()
        {
            if (IsCloudWorkspaceTransitionRunning || _isAccountRemovalRunning) return;
            if (!IsCloudWorkspaceEnabled)
            {
                BillingActionMessage = "Cloud sync is not enabled in this build.";
                return;
            }

            var scopes = _configuration.GetSection("Backend:Scopes").Get<string[]>() ?? [];
            if (!HasMicrosoftCloudSignInConfiguration)
            {
                BillingActionMessage = "Microsoft cloud sign-in is not configured in this build. Use another available sign-in method.";
                return;
            }

            var operation = BeginCloudAuthenticationOperation(isInteractiveSignIn: true);
            try
            {
                IsBillingBusy = true;
                await SaveLastAccountHintAsync(scopes);
                BillingActionMessage = "Opening Microsoft sign-in for cloud sync...";
                var microsoftAccessToken = await _graphAuthService.SignInInteractiveAsync(scopes);
                if (!IsCurrentCloudAuthenticationOperation(operation.Generation))
                {
                    return;
                }

                var session = await _backendSessionService.SignInWithMicrosoftAsync(
                    microsoftAccessToken,
                    operation.CancellationToken);
                if (!IsCurrentCloudAuthenticationOperation(operation.Generation))
                {
                    return;
                }

                ApplyAuthenticatedSession(session);
                await SaveLastAccountHintAsync(scopes);
                await FinishCloudSignInAsync(
                    "Signed in with Microsoft. Checking cloud sync access...",
                    operation.Generation, operation.CancellationToken);
            }
            catch (OperationCanceledException) when (!IsCurrentCloudAuthenticationOperation(operation.Generation))
            {
            }
            catch (Exception ex)
            {
                if (IsCurrentCloudAuthenticationOperation(operation.Generation))
                {
                    BillingActionMessage = FormatAuthError(ex);
                }
            }
            finally
            {
                CompleteCloudAuthenticationOperation(operation.Generation);
            }
        }

        private async Task SignInAppleCloudWorkspaceAsync()
        {
            if (IsCloudWorkspaceTransitionRunning || _isAccountRemovalRunning) return;
            if (!IsCloudWorkspaceEnabled)
            {
                BillingActionMessage = "Cloud sync is not enabled in this build.";
                return;
            }

            var operation = BeginCloudAuthenticationOperation(isInteractiveSignIn: true);
            try
            {
                IsBillingBusy = true;
                BillingActionMessage = "Opening Apple sign-in for cloud sync...";
                var session = await _backendSessionService.SignInWithAppleAsync(operation.CancellationToken);
                if (!IsCurrentCloudAuthenticationOperation(operation.Generation))
                {
                    return;
                }

                ApplyAuthenticatedSession(session);
                await FinishCloudSignInAsync(
                    "Signed in with Apple. Checking cloud sync access...",
                    operation.Generation, operation.CancellationToken);
            }
            catch (OperationCanceledException) when (!IsCurrentCloudAuthenticationOperation(operation.Generation))
            {
            }
            catch (Exception ex)
            {
                if (IsCurrentCloudAuthenticationOperation(operation.Generation))
                {
                    BillingActionMessage = FormatAuthError(ex);
                }
            }
            finally
            {
                CompleteCloudAuthenticationOperation(operation.Generation);
            }
        }

        private async Task SignInGoogleCloudWorkspaceAsync()
        {
            if (IsCloudWorkspaceTransitionRunning || _isAccountRemovalRunning) return;
            if (!IsCloudWorkspaceEnabled)
            {
                BillingActionMessage = "Cloud sync is not enabled in this build.";
                return;
            }

            var operation = BeginCloudAuthenticationOperation(isInteractiveSignIn: true);
            try
            {
                IsBillingBusy = true;
                BillingActionMessage = HasGoogleProvider ? "Opening Google sign-in for cloud sync..." : "Opening server sign-in...";
                var session = HasGoogleProvider
                    ? await _backendSessionService.SignInWithGoogleAsync(operation.CancellationToken)
                    : await _backendSessionService.SignInWithServerAsync(operation.CancellationToken);
                if (!IsCurrentCloudAuthenticationOperation(operation.Generation))
                {
                    return;
                }

                ApplyAuthenticatedSession(session);
                await FinishCloudSignInAsync(
                    HasGoogleProvider ? "Signed in with Google. Checking cloud sync access..." : "Checking workspace access...",
                    operation.Generation, operation.CancellationToken);
            }
            catch (OperationCanceledException) when (!IsCurrentCloudAuthenticationOperation(operation.Generation))
            {
            }
            catch (Exception ex)
            {
                if (IsCurrentCloudAuthenticationOperation(operation.Generation))
                {
                    BillingActionMessage = FormatAuthError(ex);
                }
            }
            finally
            {
                CompleteCloudAuthenticationOperation(operation.Generation);
            }
        }

        private async Task FinishCloudSignInAsync(string message, long operationGeneration, CancellationToken cancellationToken)
        {
            var account = CaptureCloudAccountOperation();
            if (account is null || !IsCurrentCloudAuthenticationOperation(operationGeneration)) return;
            BillingActionMessage = message;
            try
            {
                var snapshot = await _billingService.RefreshCloudAsync(true, cancellationToken, new(account.AccountId, account.BackendGeneration)).WaitAsync(cancellationToken);
                if (!IsCurrentCloudAuthenticationOperation(operationGeneration) || !IsCloudAccountOperationCurrent(account))
                {
                    return;
                }
                ApplyBillingSnapshot(snapshot);

                // A SignedIn lifecycle event can start shell reconciliation before Billing has
                // refreshed the user's access. Always run a post-Billing pass instead of joining
                // that earlier result so workspace selection reflects the authenticated account.
                var workspaceState = await _cloudSessionReconciliationService.ReconcileAsync(force: true);
                if (!IsCurrentCloudAuthenticationOperation(operationGeneration) || !IsCloudAccountOperationCurrent(account))
                {
                    return;
                }

                BillingActionMessage = workspaceState switch
                {
                    WorkspaceCatalogState.Available => string.Empty,
                    WorkspaceCatalogState.AccessRequired => "Signed in, but cloud workspace access is required.",
                    WorkspaceCatalogState.EnvironmentAccessDenied => CloudEnvironmentAccessDeniedException.SafeMessage,
                    WorkspaceCatalogState.Unavailable => "Signed in, but cloud data could not refresh. Try refreshing when the cloud service is available.",
                    _ => "Signed in, but cloud data could not refresh. Try refreshing."
                };

                await RefreshCloudWorkspaceDiscoveryAsync(snapshot, cancellationToken, account);
                if (IsCurrentCloudAuthenticationOperation(operationGeneration)
                    && IsCloudAccountOperationCurrent(account)
                    && (HasVerifiedCloudCatalog || HasPendingCloudMigration && HasVerifiedCloudAccess(snapshot))
                    && (!_dataModeService.IsCloudMode || HasPendingCloudMigration))
                {
                    _pendingCloudWorkspacePrompt = new(CurrentUser!.Id, _cloudWorkspaceDiscoveryGeneration,
                        PreferredCloudWorkspacePromptKind);
                }
            }
            catch (Exception) when (IsCurrentCloudAuthenticationOperation(operationGeneration) && IsCloudAccountOperationCurrent(account))
            {
                // Authentication already succeeded and the durable backend session remains valid.
                // Hosted access still fails closed until Billing and cloud data can be refreshed.
                BillingActionMessage = "Signed in, but cloud data could not refresh. Use Retry when the cloud service is available.";
            }
        }

        private void ApplyAuthenticatedSession(AuthSessionDto session)
        {
            ApplyCurrentUser(session.User);
            OnPropertyChanged(nameof(ShowSignInMethodsCard));
            OnPropertyChanged(nameof(CurrentAccountText));
            IdentityStatus = "Cloud account connected.";
            RefreshBillingCommands();
            RefreshWorkspaceDataModeStatus();
        }

        private async Task RefreshCurrentUserAsync()
        {
            var generation = _cloudAuthenticationGeneration;
            try
            {
                var user = await _backendSessionService.GetCurrentUserAsync();
                if (generation != _cloudAuthenticationGeneration) return;
                ApplyCurrentUser(user);
                OnPropertyChanged(nameof(ShowSignInMethodsCard));
                OnPropertyChanged(nameof(CurrentAccountText));
                IdentityStatus = user == null ? string.Empty : "Cloud account connected.";
                RefreshBillingCommands();
            }
            catch (CloudSessionRefreshUnavailableException ex)
            {
                if (generation != _cloudAuthenticationGeneration) return;
                ApplyCurrentUser(_backendSessionService.GetRememberedUser());
                IdentityStatus = $"Cloud account status is temporarily unavailable. {ex.Message}";
                RefreshBillingCommands();
            }
            catch (Exception ex)
            {
                if (generation != _cloudAuthenticationGeneration) return;
                ApplyCurrentUser(null);
                IdentityStatus = $"Cloud account could not be loaded. {FormatAuthError(ex)}";
                RefreshBillingCommands();
            }
        }

        private void ApplyPendingAppleAuthReturnStatus()
        {
            var message = _externalAuthReturnCoordinator.ConsumeStatusMessage();
            if (!string.IsNullOrWhiteSpace(message))
            {
                IdentityStatus = message;
            }
        }

        private async Task LinkMicrosoftIdentityAsync()
        {
            var generation = _cloudAuthenticationGeneration;
            var account = CaptureCloudAccountOperation();
            if (account is null) return;
            var scopes = _configuration.GetSection("Backend:Scopes").Get<string[]>() ?? [];
            if (scopes.Length == 0)
            {
                IdentityStatus = "Configure Backend:Scopes before linking Microsoft.";
                return;
            }

            try
            {
                IsBillingBusy = true;
                IdentityStatus = "Opening Microsoft sign-in to link this account...";
                var microsoftAccessToken = await _graphAuthService.SignInInteractiveAsync(scopes);
                if (!IsCloudAccountOperationCurrent(account)) return;
                var response = await _backendSessionService.LinkMicrosoftAsync(microsoftAccessToken, authenticationGeneration: account.BackendGeneration);
                if (!IsCloudAccountOperationCurrent(account)) return;
                ApplyCurrentUser(response.User);
                OnPropertyChanged(nameof(ShowSignInMethodsCard));
                IdentityStatus = response.Result.Equals("already_linked", StringComparison.OrdinalIgnoreCase)
                    ? "Microsoft sign-in is already linked."
                    : "Microsoft sign-in method linked.";
            }
            catch (Exception ex)
            {
                if (IsCloudAccountOperationCurrent(account)) IdentityStatus = FormatAuthError(ex);
            }
            finally
            {
                if (generation == _cloudAuthenticationGeneration) IsBillingBusy = false;
            }
        }

        private async Task LinkAppleIdentityAsync()
        {
            var generation = _cloudAuthenticationGeneration;
            var account = CaptureCloudAccountOperation();
            if (account is null) return;
            try
            {
                IsBillingBusy = true;
                IdentityStatus = "Opening Apple sign-in to link this account...";
                var response = await _backendSessionService.LinkAppleAsync(authenticationGeneration: account.BackendGeneration);
                if (!IsCloudAccountOperationCurrent(account)) return;
                ApplyCurrentUser(response.User);
                OnPropertyChanged(nameof(ShowSignInMethodsCard));
                IdentityStatus = response.Result.Equals("already_linked", StringComparison.OrdinalIgnoreCase)
                    ? "Apple sign-in is already linked."
                    : "Apple sign-in method linked.";
            }
            catch (Exception ex)
            {
                if (IsCloudAccountOperationCurrent(account)) IdentityStatus = FormatAuthError(ex);
            }
            finally
            {
                if (generation == _cloudAuthenticationGeneration) IsBillingBusy = false;
            }
        }

        private async Task UnlinkIdentityAsync(UserIdentityDisplayItem? identity)
        {
            if (identity is null)
            {
                return;
            }

            var survivingIdentity = GetUnlinkVerifiers(identity)
                .OrderByDescending(candidate => candidate.IsCurrentSessionIdentity)
                .ThenBy(candidate => candidate.ProviderName, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (survivingIdentity is null)
            {
                IdentityStatus = "Link another sign-in method before removing this one.";
                return;
            }
            await UnlinkIdentityAsync(identity, survivingIdentity);
        }

        private async Task LinkGoogleIdentityAsync()
        {
            var generation = _cloudAuthenticationGeneration;
            var account = CaptureCloudAccountOperation();
            if (account is null) return;
            try
            {
                IsBillingBusy = true;
                IdentityStatus = "Opening Google sign-in to link this account...";
                var response = await _backendSessionService.LinkGoogleAsync(authenticationGeneration: account.BackendGeneration);
                if (!IsCloudAccountOperationCurrent(account)) return;
                ApplyCurrentUser(response.User);
                OnPropertyChanged(nameof(ShowSignInMethodsCard));
                IdentityStatus = response.Result.Equals("already_linked", StringComparison.OrdinalIgnoreCase)
                    ? "Google sign-in is already linked."
                    : "Google sign-in method linked.";
            }
            catch (Exception ex)
            {
                if (IsCloudAccountOperationCurrent(account)) IdentityStatus = FormatAuthError(ex);
            }
            finally
            {
                if (generation == _cloudAuthenticationGeneration) IsBillingBusy = false;
            }
        }

        public async Task UnlinkIdentityAsync(
            UserIdentityDisplayItem identity,
            UserIdentityDisplayItem survivingIdentity, CloudAccountOperation? expectedAccount = null)
        {
            var generation = _cloudAuthenticationGeneration;
            var account = expectedAccount ?? CaptureCloudAccountOperation();
            if (!IsCloudAccountOperationCurrent(account)) return;
            try
            {
                IsBillingBusy = true;
                var currentTarget = LinkedIdentityItems.SingleOrDefault(candidate => candidate.Id == identity.Id);
                var currentSurvivor = GetUnlinkVerifiers(identity).SingleOrDefault(candidate => candidate.Id == survivingIdentity.Id);
                if (currentTarget is null || currentSurvivor is null)
                {
                    throw new InvalidOperationException("Choose another enabled sign-in method to verify removal.");
                }

                IsIdentityOperationInProgress = true;
                IdentityOperationText = $"Verifying before removing {currentTarget.ProviderName}...";
                IdentityStatus = $"Verify with {currentSurvivor.ProviderName} before removing {currentTarget.ProviderName}.";
                string grant;
                if (currentSurvivor.ProviderName.Equals("Microsoft", StringComparison.OrdinalIgnoreCase))
                {
                    var scopes = _configuration.GetSection("Backend:Scopes").Get<string[]>() ?? [];
                    if (scopes.Length == 0)
                    {
                        throw new InvalidOperationException("Configure Backend:Scopes before verifying Microsoft sign-in.");
                    }

                    var microsoftAccessToken = await _graphAuthService.SignInInteractiveAsync(scopes, selectAccount: true);
                    if (!IsCloudAccountOperationCurrent(account)) return;
                    grant = (await _backendSessionService.ReauthorizeIdentityUnlinkWithMicrosoftAsync(
                        currentTarget.Id,
                        microsoftAccessToken, authenticationGeneration: account!.BackendGeneration)).ReauthorizationGrant;
                }
                else if (currentSurvivor.ProviderName.Equals("Apple", StringComparison.OrdinalIgnoreCase))
                {
                    grant = await _backendSessionService.ReauthorizeIdentityUnlinkWithAppleAsync(currentTarget.Id, authenticationGeneration: account!.BackendGeneration);
                }
                else if (currentSurvivor.ProviderName.Equals("Google", StringComparison.OrdinalIgnoreCase))
                {
                    grant = await _backendSessionService.ReauthorizeIdentityUnlinkWithGoogleAsync(currentTarget.Id, authenticationGeneration: account!.BackendGeneration);
                }
                else
                {
                    throw new InvalidOperationException("This sign-in method cannot verify identity removal.");
                }

                if (!IsCloudAccountOperationCurrent(account)) return;
                IdentityOperationText = $"Unlinking {currentTarget.ProviderName}...";
                var completion = await _backendSessionService.UnlinkIdentityAsync(currentTarget.Id, grant, authenticationGeneration: account!.BackendGeneration);
                // Unlink rotates the session itself. Accept only that exact committed generation,
                // not whatever session happens to be current when the UI continuation runs.
                if (completion.User.Id != account.AccountId
                    || !IsCloudAccountOperationCurrent(account with { BackendGeneration = completion.AuthenticationGeneration })) return;
                ApplyCurrentUser(completion.User);
                OnPropertyChanged(nameof(ShowSignInMethodsCard));
                IdentityStatus = "Sign-in method removed.";
            }
            catch (Exception ex)
            {
                if (IsCloudAccountOperationCurrent(account)) IdentityStatus = FormatAuthError(ex);
            }
            finally
            {
                if (generation == _cloudAuthenticationGeneration)
                {
                    IsIdentityOperationInProgress = false;
                    IdentityOperationText = string.Empty;
                    IsBillingBusy = false;
                }
            }
        }

        public async Task UpdateBillingContactAsync(string email, CloudAccountOperation? expectedAccount = null)
        {
            var account = expectedAccount ?? CaptureCloudAccountOperation();
            if (string.IsNullOrWhiteSpace(email) || IsBillingBusy || IsCloudWorkspaceTransitionRunning ||
                !IsCloudAccountOperationCurrent(account))
            {
                return;
            }

            try
            {
                IsBillingBusy = true;
                if (!IsCloudAccountOperationCurrent(account)) return;
                IdentityStatus = "Updating billing email...";
                if (!IsCloudAccountOperationCurrent(account)) return;
                var user = await _backendSessionService.UpdateBillingContactAsync(email, authenticationGeneration: account!.BackendGeneration);
                if (!IsCloudAccountOperationCurrent(account)) return;
                ApplyCurrentUser(user);
                IdentityStatus = "Billing email updated.";
            }
            catch (Exception ex)
            {
                if (IsCloudAccountOperationCurrent(account)) IdentityStatus = FormatAuthError(ex);
            }
            finally
            {
                if (IsCloudAccountOperationCurrent(account)) IsBillingBusy = false;
            }
        }

        public async Task<AccountDeletionSummaryDto?> LoadAccountDeletionSummaryAsync()
        {
            var generation = _cloudAuthenticationGeneration;
            try
            {
                IsBillingBusy = true;
                BillingActionMessage = "Preparing account deletion summary...";
                var summary = await _backendSessionService.GetAccountDeletionSummaryAsync();
                if (generation != _cloudAuthenticationGeneration) return null;
                BillingActionMessage = string.Empty;
                return summary;
            }
            catch (Exception ex)
            {
                if (generation == _cloudAuthenticationGeneration) BillingActionMessage = FormatBillingError(ex);
                return null;
            }
            finally
            {
                if (generation == _cloudAuthenticationGeneration) IsBillingBusy = false;
            }
        }

        public sealed record CloudAccountOperation(int AccountId, long Generation, long BackendGeneration);

        // Sign-out is also available for a recoverable device without a current user.
        public sealed record CloudSignOutConfirmation(int? AccountId, long Generation);

        public CloudSignOutConfirmation CaptureCloudSignOutConfirmation() =>
            new(CurrentUser?.Id, _cloudAuthenticationGeneration);

        public Task SignOutCloudAccountForConfirmationAsync(CloudSignOutConfirmation confirmation) =>
            confirmation.AccountId == CurrentUser?.Id && confirmation.Generation == _cloudAuthenticationGeneration && CanSignOutCloudAccount
                ? SignOutCloudAccountAsync() : Task.CompletedTask;

        public CloudAccountOperation? CaptureCloudAccountOperation() => CurrentUser is { } user
            ? new(user.Id, _cloudAuthenticationGeneration, _backendSessionService.AuthenticationGeneration) : null;

        public bool IsCloudAccountOperationCurrent(CloudAccountOperation? operation) => operation != null
            && operation.AccountId == CurrentUser?.Id && operation.Generation == _cloudAuthenticationGeneration
            && operation.BackendGeneration == _backendSessionService.AuthenticationGeneration;

        // Successful deletion clears CurrentUser itself. Accept that expected
        // signed-out state, but not a new authentication generation/account.
        public bool CanPresentCloudAccountDeletionResult(CloudAccountOperation? operation) => operation != null
            && CurrentUser == null && operation.Generation == _cloudAuthenticationGeneration;

        public async Task<bool> SaveCloudWorkspacesLocallyForAccountDeletionAsync(CloudAccountOperation? expectedAccount = null)
        {
            if (IsCloudWorkspaceTransitionRunning || (expectedAccount != null && !IsCloudAccountOperationCurrent(expectedAccount))) return false;
            return await SaveCloudWorkspacesLocallyCoreAsync(
                "Saving cloud workspaces before account deletion...",
                "Could not move this device to local mode. Account deletion was not started.", expectedAccount);
        }

        public async Task<AccountDeletionResultDto?> DeleteCloudAccountAsync(string confirmation, bool saveLocalFirst, CloudAccountOperation? expectedAccount = null)
        {
            if (IsCloudWorkspaceTransitionRunning || !CanDeleteCloudAccount) return null;
            if (expectedAccount != null && !IsCloudAccountOperationCurrent(expectedAccount)) return null;
            var account = expectedAccount ?? CaptureCloudAccountOperation();
            if (!IsCloudAccountOperationCurrent(account)) return null;
            var userId = CurrentUser!.Id;
            var generation = _cloudAuthenticationGeneration;
            bool OwnsAccount() => generation == _cloudAuthenticationGeneration && CurrentUser?.Id == userId;
            _isAccountRemovalRunning = true;
            try
            {
                IsBillingBusy = true;
                BillingActionMessage = UsesHostedSignIn ? "Deleting Kanban cloud account..." : "Deleting server account...";
                if (!OwnsAccount()) return null;
                var deletionRequest = new AccountDeletionRequestDto(
                    confirmation,
                    AppleAuthorizationCode: null,
                    SaveLocalFirst: saveLocalFirst);
                var durable = await TryBeginDurableDeletionAsync(account!, deletionRequest);
                if (durable is not null) return durable;
                var result = await _backendSessionService.DeleteAccountAsync(deletionRequest, authenticationGeneration: account!.BackendGeneration);
                if (!OwnsAccount()) return result;
                if (!result.Deleted)
                {
                    BillingActionMessage = result.Message;
                    return result;
                }
                if (!await ApplyDeletedCloudAccountStateAsync(OwnsAccount)) return result;
                BillingActionMessage = result.Warnings.Count > 0
                    ? string.Join(" ", result.Warnings)
                    : "Cloud account deleted. This device is using local data.";
                return result;
            }
            catch (Exception ex)
            {
                if (OwnsAccount()) BillingActionMessage = FormatBillingError(ex);
                return null;
            }
            finally
            {
                _isAccountRemovalRunning = false;
                IsBillingBusy = false;
            }
        }

        private async Task SignOutCloudAccountAsync()
        {
            if (IsCloudWorkspaceTransitionRunning || IsBillingBusy) return;
            var userId = CurrentUser?.Id;
            // Sign-out itself raises SignedOut. Allow that invalidation, but never
            // apply the late result over a different account.
            bool OwnsAccount() => CurrentUser == null || CurrentUser.Id == userId;
            _isAccountRemovalRunning = true;
            var remoteSignOutConfirmed = true;
            var operation = BeginCloudAuthenticationOperation();

            try
            {
                IsBillingBusy = true;
                IdentityStatus = UsesHostedSignIn ? "Signing out of the Kanban cloud account..." : "Signing out of your server account...";

                if (CurrentUser?.Id != userId || operation.Generation != _cloudAuthenticationGeneration) return;

                try
                {
                    await _backendSessionService.SignOutAsync(operation.CancellationToken);
                }
                catch
                {
                    remoteSignOutConfirmed = false;
                }

                if (!OwnsAccount()) return;
                if (!await ApplyDeletedCloudAccountStateAsync(OwnsAccount)) return;
                IdentityStatus = string.Empty;
                BillingActionMessage = remoteSignOutConfirmed
                    ? "Signed out. This device is using local data."
                    : UsesHostedSignIn ? "Signed out on this device. Kanban cloud could not be reached to end the server session."
                    : "Signed out on this device. The server could not be reached to end your session.";
            }
            catch (Exception ex)
            {
                if (!OwnsAccount()) return;
                IdentityStatus = string.Empty;
                BillingActionMessage = FormatAuthError(ex);
            }
            finally
            {
                _isAccountRemovalRunning = false;
                CompleteCloudAuthenticationOperation(operation.Generation);
                IsBillingBusy = false;
            }
        }

        private CloudAuthenticationOperation BeginCloudAuthenticationOperation(bool isInteractiveSignIn = false)
        {
            ClearCloudWorkspaceDiscovery();
            CancellationTokenSource? previousOperation;
            CloudAuthenticationOperation operation;
            lock (_cloudAuthenticationOperationLock)
            {
                previousOperation = _cloudAuthenticationCancellation;
                _cloudAuthenticationCancellation = new CancellationTokenSource();
                _cloudAuthenticationGeneration++;
                _isInteractiveCloudSignInPending = isInteractiveSignIn;
                operation = new CloudAuthenticationOperation(
                    _cloudAuthenticationGeneration,
                    _cloudAuthenticationCancellation.Token);
            }

            previousOperation?.Cancel();
            previousOperation?.Dispose();
            IsCloudAccountResolving = true;
            NotifyCloudSignInCancellationChanged();
            return operation;
        }

        private bool IsCurrentCloudAuthenticationOperation(long generation)
        {
            lock (_cloudAuthenticationOperationLock)
            {
                return generation == _cloudAuthenticationGeneration
                    && _cloudAuthenticationCancellation is { IsCancellationRequested: false };
            }
        }

        private void CompleteCloudAuthenticationOperation(long generation)
        {
            CancellationTokenSource? completedOperation;
            lock (_cloudAuthenticationOperationLock)
            {
                if (generation != _cloudAuthenticationGeneration)
                {
                    return;
                }

                completedOperation = _cloudAuthenticationCancellation;
                _cloudAuthenticationCancellation = null;
                _isInteractiveCloudSignInPending = false;
            }

            completedOperation?.Dispose();
            IsBillingBusy = false;
            IsCloudAccountResolving = false;
            NotifyCloudSignInCancellationChanged();
            var prompt = _pendingCloudWorkspacePrompt;
            _pendingCloudWorkspacePrompt = null;
            if (prompt != null && IsCloudWorkspacePromptCurrent(prompt))
            {
                CloudWorkspacePromptRequested?.Invoke(this, prompt);
            }
        }

        private void CancelCloudSignIn()
        {
            ClearCloudWorkspaceDiscovery();
            CancellationTokenSource? canceledOperation;
            lock (_cloudAuthenticationOperationLock)
            {
                if (!_isInteractiveCloudSignInPending || _cloudAuthenticationCancellation is null)
                {
                    return;
                }

                canceledOperation = _cloudAuthenticationCancellation;
                _cloudAuthenticationCancellation = null;
                _cloudAuthenticationGeneration++;
                _isInteractiveCloudSignInPending = false;
            }

            canceledOperation.Cancel();
            canceledOperation.Dispose();
            BillingActionMessage = "Sign-in canceled.";
            IsBillingBusy = false;
            IsCloudAccountResolving = false;
            NotifyCloudSignInCancellationChanged();
        }

        private void NotifyCloudSignInCancellationChanged()
        {
            OnPropertyChanged(nameof(ShowCancelCloudSignIn));
            CancelCloudSignInCommand.NotifyCanExecuteChanged();
        }

        private readonly record struct CloudAuthenticationOperation(
            long Generation,
            CancellationToken CancellationToken);

        private async Task StartBillingCheckoutAsync(BillingPlanOption? plan)
        {
            if (!CanUseCheckout || plan is null || (!UsesHostedSignIn && !SubscriptionPlans.Contains(plan)) || CurrentUser == null || IsCloudAccountResolving || !_hasVerifiedPlanDisplay || IsBillingBusy)
            {
                return;
            }

            if (!plan.CheckoutAvailable || string.IsNullOrWhiteSpace(plan.PriceText))
            {
                BillingActionMessage = string.IsNullOrWhiteSpace(plan.PriceText)
                    ? "Current pricing is unavailable. Refresh billing before checkout."
                    : string.IsNullOrWhiteSpace(plan.CheckoutUnavailableReason)
                    ? UsesHostedSignIn ? "Personal checkout is not configured yet." : "Checkout is not configured on this server."
                    : plan.CheckoutUnavailableReason;
                return;
            }

            if (plan.IsCreditPack && !CanPurchaseAiCreditPacks)
            {
                BillingActionMessage = string.IsNullOrWhiteSpace(AiCreditPackStatus)
                    ? "AI credit packs require a plan with Kora AI."
                    : AiCreditPackStatus;
                return;
            }

            var account = CaptureCloudAccountOperation();
            if (account == null) return;
            var billingAccount = new ClientBillingAccountContext(account.AccountId, account.BackendGeneration);
            try
            {
                IsBillingBusy = true;
                OpeningCheckoutPlan = plan;
                MarkCloudCheckoutStarted();
                var message = await _billingService.StartCheckoutAsync(
                    plan,
                    BillingCheckoutReturnTarget.Settings,
                    account: billingAccount);
                if (IsCloudAccountOperationCurrent(account)) BillingActionMessage = message;
            }
            catch (ClientBillingAccountChangedException)
            {
                // Preserve feedback belonging to the current account/session.
            }
            catch (Exception ex)
            {
                if (IsCloudAccountOperationCurrent(account)) BillingActionMessage = FormatBillingError(ex);
            }
            finally
            {
                OpeningCheckoutPlan = null;
                if (IsCloudAccountOperationCurrent(account)) IsBillingBusy = false;
            }
        }

        private async Task SetUpCloudWorkspaceAsync()
        {
            if (IsBillingBusy) return;
            if (!IsCloudWorkspaceEnabled)
            {
                CloudActionMessage = "Cloud sync is not enabled in this build.";
                return;
            }

            if (CurrentUser == null || (!HasPendingCloudMigration && (_dataModeService.IsCloudMode || HasCompletedCloudMigration)))
            {
                CloudActionMessage = $"Sign in and refresh {RefreshTarget} to check the available workspace action. No local data was uploaded.";
                return;
            }

            var account = CaptureCloudAccountOperation()!;
            var requestedUserId = account.AccountId;
            var uploadSucceeded = false;
            var uploadAttempted = false;
            bool CanRestoreMigrationMode() => _backendSessionService.GetRememberedUser() is not { } remembered
                || remembered.Id == account.AccountId && _backendSessionService.AuthenticationGeneration == account.BackendGeneration;

            try
            {
                IsCloudWorkspaceTransitionRunning = true;
                OnPropertyChanged(nameof(IsCloudWorkspaceTransitionRunning));
                IsBillingBusy = true;
                CloudMigrationProgressText = "Checking access and limits";
                OnPropertyChanged(nameof(CloudMigrationProgressText));
                CloudActionMessage = "Analyzing local workspace data...";
                var analysis = HasPendingCloudMigration ? new LocalCloudMigrationAnalysis() : await _localToCloudMigrationService.AnalyzeAsync();
                // Discovery from sign-in may be stale after a dialog or local analysis.
                // Recheck the account immediately before allowing the import workflow.
                if (!await RevalidateCloudMigrationTargetAsync(account))
                {
                    return;
                }
                if (!HasPendingCloudMigration && !CanMigrateLocalWorkspaceToCurrentCloudTier(analysis, out var blockReason))
                {
                    CloudActionMessage = blockReason;
                    return;
                }

                MarkCloudSetupStarted();
                CloudActionMessage = HasPendingCloudMigration ? "Resuming and verifying the original preserved snapshot. Later local changes are not included."
                    : analysis.AttachmentCount > 0
                    ? $"Moving {analysis.WorkspaceCount:N0} workspaces, {analysis.BoardCount:N0} boards, {analysis.TaskCount:N0} tasks, and {analysis.AttachmentCount:N0} attachments to cloud. Local data is preserved as a safety archive."
                    : $"Moving {analysis.WorkspaceCount:N0} workspaces, {analysis.BoardCount:N0} boards, and {analysis.TaskCount:N0} tasks to cloud.";
                uploadAttempted = true;
                var progress = new Progress<CloudMigrationProgress>(value =>
                {
                    if (!IsCloudWorkspaceTransitionRunning || !IsCloudAccountOperationCurrent(account)) return;
                    CloudMigrationProgressText = value.TotalItems > 0
                        ? $"{value.Message}: {value.CompletedItems:N0} of {value.TotalItems:N0}"
                        : value.Message;
                    OnPropertyChanged(nameof(CloudMigrationProgressText));
                });
                var result = await _localToCloudMigrationService.UploadAsync(async cancellationToken =>
                {
                    if (!IsCloudAccountOperationCurrent(account))
                        throw new InvalidOperationException("The cloud account changed during migration.");
                    Task changeMode = Task.CompletedTask;
                    _backendSessionService.CommitAccountState(account.AccountId, account.BackendGeneration,
                        () => changeMode = _dataModeService.SetModeAsync(WorkspaceDataMode.Cloud));
                    await changeMode;
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsCloudAccountOperationCurrent(account))
                        throw new InvalidOperationException("The cloud account changed during migration.");
                    var state = await _cloudSessionReconciliationService.ReconcileAsync(force: true);
                    if (!IsCloudAccountOperationCurrent(account))
                        throw new InvalidOperationException("The cloud account changed during migration.");
                    if (state != WorkspaceCatalogState.Available)
                        throw new InvalidOperationException("The uploaded cloud workspace could not be opened. Resume verification after restoring access.");
                }, progress, expectedUserProfileId: requestedUserId, expectedAuthenticationGeneration: account.BackendGeneration);
                uploadSucceeded = result.Success;
                if (!result.Success && CanRestoreMigrationMode() && _dataModeService.IsCloudMode)
                {
                    await _dataModeService.SetModeAsync(WorkspaceDataMode.Local);
                }
                if (!IsCloudAccountOperationCurrent(account))
                {
                    return;
                }
                CloudActionMessage = result.Message;
                if (!result.Success)
                {
                    // A returned failure can follow a committed import just like an exception.
                    await RecoverCloudDiscoveryAfterUploadAsync(account);
                    if (IsCloudAccountOperationCurrent(account))
                        CloudActionMessage = result.Message;
                    return;
                }
                if (result.Success)
                {
                    ClearKeepLocalAcknowledged();
                    _settings.Set(CloudWorkspaceActiveInfoDismissedForSetting, string.Empty);
                }

                RefreshWorkspaceDataModeStatus();
                var snapshot = await _billingService.RefreshCloudAsync(true, account: new(account.AccountId, account.BackendGeneration));
                if (!IsCloudAccountOperationCurrent(account))
                {
                    return;
                }
                ApplyBillingSnapshot(snapshot);
                await RefreshCloudWorkspaceDiscoveryAsync(snapshot, account: account);
            }
            catch (Exception ex)
            {
                // A signed-out device can safely return to local mode. A replacement
                // authenticated session must retain its independently selected mode.
                if (!uploadSucceeded && uploadAttempted && CanRestoreMigrationMode() && _dataModeService.IsCloudMode)
                {
                    try { await _dataModeService.SetModeAsync(WorkspaceDataMode.Local); }
                    catch (Exception)
                    {
                        if (IsCloudAccountOperationCurrent(account))
                            CloudActionMessage = "The cloud move could not be confirmed, and this device could not return to local mode. Your migration snapshot is preserved. Restart and review recovery before continuing.";
                        return;
                    }
                }

                if (!IsCloudAccountOperationCurrent(account)) return;
                CloudActionMessage = uploadSucceeded
                    ? UsesHostedSignIn
                        ? "The cloud move completed, but billing could not refresh. Cloud mode remains active. Use Refresh billing when the service is available."
                        : "The move completed. Cloud mode remains active. Refresh access when your server is available."
                    : uploadAttempted
                        ? "The cloud move could not be confirmed and may have uploaded some data. Local mode remains active. Check your cloud workspaces before trying another move."
                        : $"Cloud setup failed. Local workspace is still active. {FormatBillingError(ex)}";
                if (uploadAttempted) await RecoverCloudDiscoveryAfterUploadAsync(account);
            }
            finally
            {
                IsCloudWorkspaceTransitionRunning = false;
                OnPropertyChanged(nameof(IsCloudWorkspaceTransitionRunning));
                IsBillingBusy = false;
                RefreshWorkspaceDataModeStatus();
                RefreshBillingCommands();
            }
        }

        private async Task RecoverCloudDiscoveryAfterUploadAsync(CloudAccountOperation account)
        {
            var userId = account.AccountId;
            if (!IsCloudAccountOperationCurrent(account)) return;
            try
            {
                var snapshot = await _billingService.RefreshCloudAsync(true, account: new(userId, account.BackendGeneration));
                if (!IsCloudAccountOperationCurrent(account)) return;
                ApplyBillingSnapshot(snapshot);
                await RefreshCloudWorkspaceDiscoveryAsync(snapshot, account: account);
            }
            catch (Exception)
            {
                // The import succeeded or has an uncertain outcome. Keep the recovery message;
                // never retry the upload merely because discovery/reconciliation is unavailable.
                if (IsCloudAccountOperationCurrent(account))
                    ClearCloudWorkspaceDiscovery();
            }
        }

        private bool IsCloudMigrationAccountCurrent(int userId, long generation) =>
            CurrentUser?.Id == userId && _cloudAuthenticationGeneration == generation &&
            (HasPendingCloudMigration || !_dataModeService.IsCloudMode && !HasCompletedCloudMigration);

        private async Task<bool> RevalidateCloudMigrationTargetAsync(CloudAccountOperation account)
        {
            var userId = account.AccountId;
            var generation = account.Generation;
            if (!IsCloudAccountOperationCurrent(account)) return false;
            if (!IsCloudMigrationAccountCurrent(userId, generation)) return false;
            ClearCloudWorkspaceDiscovery();
            var snapshot = await _billingService.RefreshCloudAsync(true, account: new(userId, account.BackendGeneration));
            if (!IsCloudAccountOperationCurrent(account) || !IsCloudMigrationAccountCurrent(userId, generation)) return false;

            ApplyBillingSnapshot(snapshot);
            await RefreshCloudWorkspaceDiscoveryAsync(snapshot, account: account);
            if (!IsCloudAccountOperationCurrent(account) || !IsCloudMigrationAccountCurrent(userId, generation)) return false;
            if (HasPendingCloudMigration) return HasVerifiedCloudAccess(snapshot);
            if (!HasVerifiedCloudCatalog)
            {
                CloudActionMessage = _cloudWorkspaceCatalog is { IsAvailable: false } failedCatalog
                    ? $"{failedCatalog.Message} No local data was uploaded."
                    : $"Cloud access and workspaces could not be verified. No local data was uploaded. Refresh {RefreshTarget} to try again.";
                return false;
            }
            if (HasNonReusableCloudWorkspaces)
            {
                CloudActionMessage = "Your account now has cloud workspaces. No local data was uploaded. Choose Use cloud workspace to open them instead.";
                return false;
            }
            return true;
        }

        private Task KeepLocalWorkspaceAsync()
        {
            MarkKeepLocalAcknowledged();
            CloudActionMessage = $"This workspace will stay local. You can move it to cloud from {AccountTitle} whenever you're ready.";
            RefreshWorkspaceDataModeStatus();
            RefreshBillingCommands();
            return Task.CompletedTask;
        }

        public void RecordStayLocalAfterCloudSignIn()
        {
            MarkKeepLocalAcknowledged();
            CloudActionMessage = "You are signed in, but this device is still using local data. Your local work is not uploaded to cloud.";
            RefreshWorkspaceDataModeStatus();
            RefreshBillingCommands();
        }

        public async Task StayLocalAfterPendingCloudMoveAsync()
        {
            if (IsCloudWorkspaceTransitionRunning || !HasPendingCloudMigration) return;
            await _dataModeService.SetModeAsync(WorkspaceDataMode.Local);
            MarkKeepLocalAcknowledged();
            CloudActionMessage = "This device is using local data. The original cloud-move snapshot is preserved for Resume; later local changes are not included in that snapshot.";
            RefreshWorkspaceDataModeStatus();
            RefreshBillingCommands();
        }

        private async Task SaveCloudWorkspacesLocallyAsync()
        {
            _ = await SaveCloudWorkspacesLocallyForAccountAsync(CaptureCloudAccountOperation());
        }

        public CloudOffboardingRecovery? LocalSaveRecovery { get; private set; }
        public bool HasLocalSaveRecovery => LocalSaveRecovery != null;

        public sealed record LocalSaveRecoveryOwner(int? AccountId, long Generation, WorkspaceDataMode Mode);

        public LocalSaveRecoveryOwner CaptureLocalSaveRecoveryOwner()
        {
            var generation = _backendSessionService.AuthenticationGeneration;
            return new(_backendSessionService.GetRememberedUser()?.Id, generation, _dataModeService.CurrentMode);
        }

        public async Task RepairLocalSaveAsync(CloudOffboardingRecovery recovery, LocalSaveRecoveryOwner owner)
        {
            if (owner != CaptureLocalSaveRecoveryOwner() || IsBillingBusy || IsCloudWorkspaceTransitionRunning || !recovery.CanRepair) return;
            IsCloudWorkspaceTransitionRunning = true;
            OnPropertyChanged(nameof(IsCloudWorkspaceTransitionRunning));
            IsBillingBusy = true;
            try
            {
                if (owner != CaptureLocalSaveRecoveryOwner()) return;
                CloudActionMessage = "Preserving current local data and repairing the interrupted local save...";
                if (owner != CaptureLocalSaveRecoveryOwner()) return;
                var message = await _cloudToLocalOffboardingService.RepairLocalRecoveryAsync(recovery.ConfirmationToken);
                void Publish()
                {
                    if (owner != CaptureLocalSaveRecoveryOwner()) return;
                    if (owner.Mode == WorkspaceDataMode.Local) _workspaceSelectionService?.ClearSessionState();
                    if (owner == CaptureLocalSaveRecoveryOwner()) CloudActionMessage = message;
                }
                if (owner.AccountId is int id) _backendSessionService.CommitAccountState(id, owner.Generation, Publish);
                else Publish();
            }
            catch (Exception ex)
            {
                if (owner == CaptureLocalSaveRecoveryOwner())
                    CloudActionMessage = $"Local recovery could not finish. Keep all safety backups and attachment files. {FormatBillingError(ex)}";
            }
            finally
            {
                IsCloudWorkspaceTransitionRunning = false;
                OnPropertyChanged(nameof(IsCloudWorkspaceTransitionRunning));
                IsBillingBusy = false;
                RefreshWorkspaceDataModeStatus();
            }
        }

        public Task<bool> SaveCloudWorkspacesLocallyForAccountAsync(CloudAccountOperation? account)
        {
            if (!CanSaveCloudWorkspacesLocally || !IsCloudAccountOperationCurrent(account)) return Task.FromResult(false);
            return SaveCloudWorkspacesLocallyCoreAsync(
                "Saving cloud workspaces to this device...",
                "Could not complete the local save. Preserve the safety backup if recovery is required.", account);
        }

        private async Task<bool> SaveCloudWorkspacesLocallyCoreAsync(string startMessage, string failurePrefix, CloudAccountOperation? expectedAccount = null)
        {
            if (IsBillingBusy || IsCloudWorkspaceTransitionRunning) return false;
            var account = expectedAccount ?? CaptureCloudAccountOperation();
            if (!IsCloudAccountOperationCurrent(account)) return false;
            var offboardingAccount = new CloudOffboardingAccountContext(account!.AccountId, account.BackendGeneration);
            var billingAccount = new ClientBillingAccountContext(account.AccountId, account.BackendGeneration);
            _isAccountRemovalRunning = true;
            try
            {
                IsBillingBusy = true;
                if (!IsCloudAccountOperationCurrent(account)) return false;
                CloudActionMessage = startMessage;
                if (!IsCloudAccountOperationCurrent(account)) return false;
                var result = await _cloudToLocalOffboardingService.SaveCloudWorkspacesLocallyAsync(account: offboardingAccount);
                if (!IsCloudAccountOperationCurrent(account)) return false;
                CloudActionMessage = result.Message;
                if (result.Success)
                {
                    ClearCloudSetupStarted();
                    ClearKeepLocalAcknowledged();
                    try
                    {
                        var snapshot = await _billingService.RefreshCloudAsync(true, account: billingAccount);
                        if (!IsCloudAccountOperationCurrent(account)) return false;
                        ApplyBillingSnapshot(snapshot, persistLastKnown: false);
                        await RefreshCloudWorkspaceDiscoveryAsync(snapshot, account: account);
                    }
                    catch (Exception ex)
                    {
                        // The local copy and handoff have committed. Billing is UI
                        // reconciliation, not another prerequisite for that save.
                        if (!IsCloudAccountOperationCurrent(account)) return false;
                        BillingActionMessage = UsesHostedSignIn
                            ? $"Local save completed. Cloud billing could not be refreshed: {FormatBillingError(ex)}"
                            : "Local save completed. Refresh access when your server is available.";
                    }
                    if (!IsCloudAccountOperationCurrent(account)) return false;
                }

                RefreshWorkspaceDataModeStatus();
                return result.Success;
            }
            catch (Exception ex)
            {
                if (!IsCloudAccountOperationCurrent(account)) return false;
                CloudActionMessage = $"{failurePrefix} {FormatBillingError(ex)}";
                RefreshWorkspaceDataModeStatus();
                return false;
            }
            finally
            {
                _isAccountRemovalRunning = false;
                IsBillingBusy = false;
            }
        }

        private async Task UseCloudWorkspaceAsync()
        {
            if (IsBillingBusy) return;
            if (!IsCloudWorkspaceEnabled)
            {
                CloudActionMessage = "Cloud sync is not enabled in this build.";
                return;
            }

            if (CurrentUser == null)
            {
                CloudActionMessage = "Sign in before switching this device to the cloud workspace.";
                return;
            }

            var previousMode = _dataModeService.CurrentMode;
            var switchedMode = false;
            var account = CaptureCloudAccountOperation()!;

            try
            {
                IsBillingBusy = true;
                CloudActionMessage = "Switching this device to the cloud workspace...";
                ClearCloudWorkspaceDiscovery();

                var snapshot = await _billingService.RefreshCloudAsync(true, account: new(account.AccountId, account.BackendGeneration));
                if (!IsCloudAccountOperationCurrent(account))
                {
                    return;
                }
                if (!HasVerifiedCloudAccess(snapshot))
                {
                    ApplyBillingSnapshot(snapshot);
                    CloudActionMessage = snapshot.State == ClientBillingState.Unavailable
                        ? BillingStatus
                        : WorkspaceAccessRequiredMessage;
                    return;
                }

                await RefreshCloudWorkspaceDiscoveryAsync(snapshot, account: account);
                if (!IsCloudAccountOperationCurrent(account))
                {
                    return;
                }
                if (!HasVerifiedCloudCatalog) return;
                if (!HasExistingCloudWorkspaces)
                {
                    CloudActionMessage = $"Your cloud workspaces could not be opened. This device is still using local data. Refresh {RefreshTarget} to check again.";
                    return;
                }

                MarkCloudSetupStarted();
                ClearKeepLocalAcknowledged();
                _settings.Set(CloudWorkspaceActiveInfoDismissedForSetting, string.Empty);
                Task changeMode = Task.CompletedTask;
                _backendSessionService.CommitAccountState(account.AccountId, account.BackendGeneration,
                    () => changeMode = _dataModeService.SetModeAsync(WorkspaceDataMode.Cloud));
                await changeMode;
                switchedMode = previousMode != _dataModeService.CurrentMode;

                if (!IsCloudAccountOperationCurrent(account)) return;
                var workspaceState = await _cloudSessionReconciliationService.ReconcileAsync(force: true);
                if (!IsCloudAccountOperationCurrent(account)) return;
                if (workspaceState != WorkspaceCatalogState.Available)
                {
                    if (switchedMode)
                    {
                        await _dataModeService.SetModeAsync(previousMode);
                        switchedMode = false;
                    }

                    if (!IsCloudAccountOperationCurrent(account)) return;
                    CloudActionMessage = workspaceState switch
                    {
                        WorkspaceCatalogState.SignInRequired => "Sign in again before switching this device to the cloud workspace.",
                        WorkspaceCatalogState.AccessRequired => WorkspaceAccessRequiredMessage,
                        WorkspaceCatalogState.EnvironmentAccessDenied => CloudEnvironmentAccessDeniedException.SafeMessage,
                        _ => "Cloud workspace data could not be loaded. This device is still using local data. Try again when the cloud service is available."
                    };
                    return;
                }

                ApplyBillingSnapshot(snapshot);
                CloudActionMessage = "Cloud workspace is active.";
            }
            catch (Exception ex)
            {
                if (!IsCloudAccountOperationCurrent(account)) return;
                if (switchedMode && previousMode != _dataModeService.CurrentMode)
                {
                    await _dataModeService.SetModeAsync(previousMode);
                }

                if (IsCloudAccountOperationCurrent(account))
                    CloudActionMessage = $"Could not switch to the cloud workspace. This device is still using local data. {FormatBillingError(ex)}";
            }
            finally
            {
                if (CurrentUser?.Id == account.AccountId && _cloudAuthenticationGeneration == account.Generation)
                    IsBillingBusy = false;
                RefreshWorkspaceDataModeStatus();
                RefreshBillingCommands();
            }
        }

        private void ApplyBillingSnapshot(ClientBillingSnapshot snapshot, bool persistLastKnown = true)
        {
            if (snapshot.State == ClientBillingState.CloudOpen) _isKnownOpenBackend = true;
            else if (snapshot.IsCloudStatus && snapshot.State is ClientBillingState.Active or ClientBillingState.Required or ClientBillingState.PastDue)
                _isKnownOpenBackend = false;
            _isCachedPlanDisplay = false;
            _hasVerifiedPlanDisplay = snapshot.IsCloudStatus && snapshot.State is not
                (ClientBillingState.Unavailable or ClientBillingState.EnvironmentAccessDenied or ClientBillingState.CloudOpen);
            NotifySectionAvailabilityChanged();
            _currentBillingSnapshot = snapshot;
            _hasCloudWorkspaceAccessFromSnapshot = snapshot.IsCloudStatus && snapshot.HasWorkspaceAccess;
            MarkCloudAccessReady(snapshot);
            _isBackendUnavailable = snapshot.State == ClientBillingState.Unavailable
                && snapshot.Title.Contains("backend", StringComparison.OrdinalIgnoreCase);
            _isCloudSignInRequired = snapshot.State == ClientBillingState.EnvironmentAccessDenied
                || snapshot.State == ClientBillingState.Unavailable
                && snapshot.Title.Contains("sign in", StringComparison.OrdinalIgnoreCase);
            BillingPresentationMode = ToPresentationMode(snapshot);
            _billingPlanCode = snapshot.Entitlements?.PlanCode ?? snapshot.Status?.PlanCode ?? string.Empty;
            BillingTitle = snapshot.Title;
            BillingStatus = !UsesHostedSignIn && snapshot.State == ClientBillingState.Unavailable
                && snapshot.Title != "Account deletion"
                ? _isCloudSignInRequired ? "Sign in again to check your workspace access."
                    : "Your server could not verify access. Check the connection and retry."
                : snapshot.Message;
            var planName = string.IsNullOrWhiteSpace(_billingPlanCode)
                ? (snapshot.IsCloudStatus ? "No active plan" : "Local workspace")
                : _billingPlanCode;
            BillingPlan = UsesHostedSignIn ? FormatPlanDisplayName(planName) : snapshot.IndependentPlanName ?? planName;
            BillingManagement = CanUseCheckout ? FormatManagement(snapshot) : "Managed by your server";
            OnPropertyChanged(nameof(PlanSummary));
            BillingRenewal = FormatBillingRenewal(snapshot);
            BillingWorkspaceAccess = snapshot.HasWorkspaceAccess
                ? snapshot.MaxWorkspaces is null ? "Unlimited workspaces" : $"{FormatCredits(snapshot.MaxWorkspaces.Value)} {(snapshot.MaxWorkspaces.Value == 1 ? "workspace" : "workspaces")}"
                : UsesHostedSignIn ? "Subscription required" : "Access restricted";
            BillingAiAccess = snapshot.HasAiAssistant ? "Available" : UsesHostedSignIn ? "Upgrade required" : "Unavailable";
            BillingBoardLimit = snapshot.MaxBoards is null ? "Unlimited" : FormatCredits(snapshot.MaxBoards.Value);
            BillingTaskLimit = snapshot.MaxTasks is null ? "Unlimited" : FormatCredits(snapshot.MaxTasks.Value);
            ApplyStorageUsage(snapshot.StorageUsage);

            ApplyUsage(snapshot.Usage, snapshot.AiCredits);
            // A server can report a plan and limits without offering the hosted checkout flow.
            var offerHostedPurchases = UsesHostedSignIn && _hasVerifiedPlanDisplay;
            ReplaceCollection(SubscriptionPlans, CanUseCheckout && _hasVerifiedPlanDisplay ? snapshot.SubscriptionPlans : []);
            ReplaceCollection(CreditPacks, offerHostedPurchases ? snapshot.CreditPacks : []);
            ApplyCloudPlanComparison(snapshot);
            ShowBillingManagement = CanUseCheckout && _hasVerifiedPlanDisplay && (UsesHostedSignIn && snapshot.Status?.ManagementMode == "play_store"
                || ((snapshot.State == ClientBillingState.Active || snapshot.State == ClientBillingState.PastDue)
                    && snapshot.Status?.ManagementMode == "portal"));
            var currentPlanCode = snapshot.Entitlements?.PlanCode ?? snapshot.Status?.PlanCode;
            ShowSubscriptionPlans = CanUseCheckout && _hasVerifiedPlanDisplay
                && !IsNativeStoreManagementMode(snapshot.Status)
                && SubscriptionPlans.Any(plan => !plan.PlanCode.Equals(currentPlanCode, StringComparison.OrdinalIgnoreCase));
            CanPurchaseAiCreditPacks = offerHostedPurchases && snapshot.State == ClientBillingState.Active && snapshot.HasAiAssistant;
            AiCreditPackStatus = !offerHostedPurchases || _canPurchaseAiCreditPacks
                ? string.Empty
                : "AI credit packs require the Personal plan because Kora AI is not included with Free Cloud.";
            ShowCreditPacks = snapshot.State == ClientBillingState.Active && CreditPacks.Count > 0;
            if (persistLastKnown)
            {
                PersistLastKnownCloudBillingDisplay(snapshot);
            }

            RefreshWorkspaceDataModeStatus();
            OnPropertyChanged(nameof(ShowCloudBackendDiagnostics));
            OnPropertyChanged(nameof(ShowCloudBillingDetailsResolvingCard));
            OnPropertyChanged(nameof(CloudSignInButtonText));
            OnPropertyChanged(nameof(MicrosoftCloudSignInButtonText));
            OnPropertyChanged(nameof(AppleCloudSignInButtonText));
            OnPropertyChanged(nameof(ShowCloudSignIn));
            NotifySignInVisibility();
        }

        private static string FormatBillingRenewal(ClientBillingSnapshot snapshot)
        {
            var status = snapshot.Status;
            if (status is not null &&
                string.Equals(status.ManagementMode, "complimentary", StringComparison.OrdinalIgnoreCase))
            {
                if (status.AccessExpiresAt is not DateTimeOffset accessExpiresAt)
                {
                    return "Complimentary access";
                }

                var accessDate = accessExpiresAt.LocalDateTime.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
                return $"Access through {accessDate}";
            }

            if (status?.CurrentPeriodEnd is not DateTimeOffset renewal)
            {
                return snapshot.IsCloudStatus ? "No renewal date" : "Not applicable";
            }

            var date = renewal.LocalDateTime.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
            // An Apple transaction confirms the paid period, but a missing renewal
            // preference is also represented by CancelAtPeriodEnd = false.
            if (string.Equals(status.ManagementMode?.Trim(), "app_store", StringComparison.OrdinalIgnoreCase) ||
                status.Provider?.Trim().ToLowerInvariant() is "apple" or "app_store" or "appstore" or "ios")
            {
                if (snapshot.State != ClientBillingState.Active || !snapshot.HasWorkspaceAccess ||
                    string.Equals(snapshot.Entitlements?.PlanCode ?? status.PlanCode, "free", StringComparison.OrdinalIgnoreCase) ||
                    status.SubscriptionStatus?.Trim().ToLowerInvariant() is not ("active" or "trialing"))
                    return $"Billing period ends {date}";

                return status.CancelAtPeriodEnd ? $"Access ends {date}" : $"Access through {date}";
            }

            return status.CancelAtPeriodEnd
                ? $"Cancels on {date}"
                : $"Renews {date}";
        }

        private void ApplyCloudPlanComparison(ClientBillingSnapshot snapshot)
        {
            if (!CanUseCheckout || !ShouldShowCloudPlanComparison(snapshot))
            {
                ShowCloudPlanComparison = false;
                CloudPlanComparisonPlans.Clear();
                return;
            }

            var currentPlanCode = snapshot.Entitlements?.PlanCode ?? snapshot.Status?.PlanCode;
            if (!UsesHostedSignIn)
            {
                var serverPlans = snapshot.SubscriptionPlans.Select(plan =>
                {
                    var current = plan.PlanCode == currentPlanCode;
                    var showButton = !current && plan.BillingInterval != "free" && snapshot.Status?.ManagementMode == "checkout";
                    return new CloudBillingPlanDisplayItem(
                        plan.PlanCode, plan.DisplayName, current ? "Current plan" : "Server plan",
                        string.IsNullOrWhiteSpace(plan.PriceText) ? "Pricing unavailable" : plan.PriceText,
                        string.IsNullOrWhiteSpace(plan.SummaryText) ? [] : [new CloudPlanBenefit(plan.SummaryText, true)],
                        current, false, showButton, plan.ButtonText, showButton && plan.CheckoutAvailable,
                        plan.CheckoutUnavailableReason ?? "", showButton && plan.CheckoutAvailable ? plan : null);
                }).ToList();
                ReplaceCollection(CloudPlanComparisonPlans, serverPlans);
                ShowCloudPlanComparison = serverPlans.Count > 0;
                return;
            }

            if (string.IsNullOrWhiteSpace(currentPlanCode) && snapshot.HasWorkspaceAccess)
            {
                currentPlanCode = "free";
            }

            var personalPlan = snapshot.SubscriptionPlans.FirstOrDefault(plan =>
                plan.PlanCode.Equals("personal_monthly", StringComparison.OrdinalIgnoreCase));
            var canUseWebCheckout = !IsNativeStoreManagementMode(snapshot.Status);
            var plans = new List<CloudBillingPlanDisplayItem>
            {
                CreateFreeCloudPlanComparison(currentPlanCode, snapshot),
                CreatePersonalPlanComparison(personalPlan, currentPlanCode, canUseWebCheckout)
            };

            ReplaceCollection(CloudPlanComparisonPlans, plans);
            ShowCloudPlanComparison = CloudPlanComparisonPlans.Count > 0;
        }

        private static bool ShouldShowCloudPlanComparison(ClientBillingSnapshot snapshot)
        {
            if (!snapshot.IsCloudStatus || snapshot.State is ClientBillingState.LocalOpen
                or ClientBillingState.CloudOpen
                or ClientBillingState.EnvironmentAccessDenied
                or ClientBillingState.Unavailable)
            {
                return false;
            }

            return snapshot.Status?.ManagementMode != "disabled";
        }

        private static CloudBillingPlanDisplayItem CreateFreeCloudPlanComparison(string? currentPlanCode, ClientBillingSnapshot snapshot)
        {
            var isCurrent = string.Equals(currentPlanCode, "free", StringComparison.OrdinalIgnoreCase);
            var freePlan = snapshot.SubscriptionPlans.FirstOrDefault(plan => plan.PlanCode == "free")?.Plan;
            var features = isCurrent ? snapshot.Entitlements?.Features : freePlan?.EffectiveFeatures;
            var limits = new BillingEntitlementsDto("kanban_tasker", string.Empty, "free", "inactive", features ?? new Dictionary<string, object?>());
            var workspaces = limits.GetNumber("max_workspaces") ?? 1;
            var boards = limits.GetNumber("max_boards") ?? 3;
            return new CloudBillingPlanDisplayItem(
                "free",
                "Free Cloud",
                isCurrent ? "Current tier" : "Starter tier",
                "Included after sign-in",
                BuildFreeBenefitLines(workspaces, boards, limits.GetNumber("max_tasks") ?? 75,
                    limits.GetNumber("max_lists") ?? 3, limits.GetNumber("max_list_items") ?? 30),
                isCurrent,
                false,
                false,
                string.Empty,
                false,
                string.Empty,
                null);
        }

        private static IReadOnlyList<CloudPlanBenefit> BuildFreeBenefitLines(int workspaces, int boards, int tasks, int lists, int listItems) =>
        [
            new($"{workspaces:N0} {(workspaces == 1 ? "workspace" : "workspaces")}", true),
            new($"{boards:N0} {(boards == 1 ? "board" : "boards")}", true),
            new($"{tasks:N0} tasks total across your account", true),
            new("Completed tasks count until archived", false),
            new($"{lists:N0} lists", true),
            new($"{listItems:N0} list items", true),
            new("Due reminders and notifications", true),
            new("No attachment uploads", false),
            new("No Kora AI", false),
            new("No Microsoft To Do import", false),
            new("No AI credits included per billing period", false),
            new("No optional AI credit packs", false)
        ];

        private static CloudBillingPlanDisplayItem CreatePersonalPlanComparison(
            BillingPlanOption? personalPlan,
            string? currentPlanCode,
            bool canUseWebCheckout)
        {
            const string planCode = "personal_monthly";
            var isCurrent = string.Equals(currentPlanCode, planCode, StringComparison.OrdinalIgnoreCase);
            var hasCurrentPrice = !string.IsNullOrWhiteSpace(personalPlan?.PriceText);
            var checkoutUnavailableReason = personalPlan?.CheckoutUnavailableReason;
            if (string.IsNullOrWhiteSpace(checkoutUnavailableReason) && personalPlan is null)
            {
                checkoutUnavailableReason = "Personal checkout is not configured yet.";
            }

            if (!canUseWebCheckout && !isCurrent)
            {
                checkoutUnavailableReason = "Personal checkout is managed outside this app.";
            }

            if (personalPlan is not null && !hasCurrentPrice)
                checkoutUnavailableReason = "Current pricing is unavailable. Refresh billing before checkout.";

            var checkoutAvailable = !isCurrent
                && canUseWebCheckout
                && hasCurrentPrice
                && personalPlan?.CheckoutAvailable == true;
            return new CloudBillingPlanDisplayItem(
                planCode,
                personalPlan?.DisplayName ?? "Personal Monthly",
                isCurrent ? "Current tier" : "Upgrade tier",
                hasCurrentPrice ? personalPlan!.PriceText : "Current pricing unavailable",
                BuildPersonalBenefitLines(personalPlan).Select(text => new CloudPlanBenefit(text, true)).ToArray(),
                isCurrent,
                !isCurrent,
                !isCurrent,
                personalPlan?.ButtonText ?? "Subscribe to Personal",
                checkoutAvailable,
                checkoutAvailable ? string.Empty : checkoutUnavailableReason ?? "Personal checkout is not configured yet.",
                hasCurrentPrice ? personalPlan : null);
        }

        private static IReadOnlyList<string> BuildPersonalBenefitLines(BillingPlanOption? personalPlan)
        {
            var summaryLines = SplitPlanSummary(personalPlan?.SummaryText);
            if (summaryLines.Count > 0)
            {
                return summaryLines;
            }

            return
            [
                "Unlimited workspaces",
                "Unlimited boards",
                "Unlimited tasks",
                "Unlimited lists",
                "Unlimited list items",
                "25 GB account attachment storage",
                "Kora AI",
                "Microsoft To Do import (Beta)",
                "Due reminders and notifications",
                "250 AI credits per billing period",
                "Unused AI credits roll over",
                "Optional AI credit packs"
            ];
        }

        private static IReadOnlyList<string> SplitPlanSummary(string? summaryText)
        {
            if (string.IsNullOrWhiteSpace(summaryText))
            {
                return [];
            }

            return summaryText
                .Trim()
                .TrimEnd('.')
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(part => !string.IsNullOrWhiteSpace(part))
                .Select(part => part.EndsWith(".", StringComparison.Ordinal) ? part[..^1] : part)
                .ToList();
        }

        private bool IsBillingActionWarning(string? message)
        {
            if (BillingPresentationMode == SettingsBillingPresentationMode.Unavailable || _isBackendUnavailable)
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(message))
            {
                return false;
            }

            return message.Contains("not reachable", StringComparison.OrdinalIgnoreCase)
                || message.Contains("unavailable", StringComparison.OrdinalIgnoreCase)
                || message.Contains("did not respond", StringComparison.OrdinalIgnoreCase)
                || message.Contains("could not", StringComparison.OrdinalIgnoreCase)
                || message.Contains("failed", StringComparison.OrdinalIgnoreCase)
                || message.Contains("unable to", StringComparison.OrdinalIgnoreCase);
        }

        private bool TryApplyLastKnownCloudBillingSnapshot(string? actionMessage = null)
        {
            // A self-hosted server can disable Billing between launches. Never use
            // yesterday's display cache as evidence of the current server capabilities.
            if (!UsesHostedSignIn) return false;
            var cached = _settings.Get<LastKnownCloudBillingDisplay?>(CloudLastBillingSnapshotSetting, null);
            if (cached is null || CurrentUser is null || cached.AccountId != CurrentUser.Id
                || cached.BackendOrigin != BillingDisplayOrigin)
            {
                return false;
            }

            ApplyLastKnownCloudBillingDisplay(cached);
            if (!string.IsNullOrWhiteSpace(actionMessage))
            {
                BillingActionMessage = actionMessage;
            }

            return true;
        }

        private void ApplyCloudRefreshFailureOverLastKnownBilling(ClientBillingSnapshot failure)
        {
            _isBackendUnavailable = failure.Title.Contains("backend", StringComparison.OrdinalIgnoreCase);
            _isCloudSignInRequired = failure.Title.Contains("sign in", StringComparison.OrdinalIgnoreCase);
            if (_isCloudSignInRequired)
            {
                BillingStatus = PrefixLastKnown(BillingStatus);
                BillingWorkspaceAccess = PrefixLastKnown(BillingWorkspaceAccess);
                BillingAiAccess = PrefixLastKnown(BillingAiAccess);
                BillingBoardLimit = PrefixLastKnown(BillingBoardLimit);
                BillingTaskLimit = PrefixLastKnown(BillingTaskLimit);
                BillingCreditsRemaining = PrefixLastKnown(BillingCreditsRemaining);
            }

            BillingActionMessage = UsesHostedSignIn ? failure.Message : BillingStatus;
            ShowCloudPlanComparison = false;
            CloudPlanComparisonPlans.Clear();
            RefreshWorkspaceDataModeStatus();
            OnPropertyChanged(nameof(ShowCloudBackendDiagnostics));
            OnPropertyChanged(nameof(CloudSignInButtonText));
            OnPropertyChanged(nameof(MicrosoftCloudSignInButtonText));
            OnPropertyChanged(nameof(AppleCloudSignInButtonText));
            OnPropertyChanged(nameof(ShowCloudSignIn));
            NotifySignInVisibility();
            RefreshBillingCommands();
        }

        private static string PrefixLastKnown(string value) =>
            string.IsNullOrWhiteSpace(value) || value.StartsWith("Last known", StringComparison.OrdinalIgnoreCase)
                ? value
                : $"Last known: {value}";

        private void PersistLastKnownCloudBillingDisplay(ClientBillingSnapshot snapshot)
        {
            if (CurrentUser is null || !snapshot.IsCloudStatus || snapshot.State is
                ClientBillingState.Unavailable or ClientBillingState.EnvironmentAccessDenied)
            {
                return;
            }

            _settings.Set(
                CloudLastBillingSnapshotSetting,
                new LastKnownCloudBillingDisplay(
                    BillingPresentationMode,
                    BillingTitle,
                    BillingStatus,
                    BillingPlan,
                    BillingManagement,
                    BillingRenewal,
                    BillingWorkspaceAccess,
                    BillingAiAccess,
                    BillingBoardLimit,
                    BillingCreditsRemaining,
                    BillingIncludedCredits,
                    BillingPurchasedCredits,
                    BillingUsedCredits,
                    BillingReservedCredits,
                    ShowBillingManagement,
                    BillingIncludedBalance,
                    BillingIncludedBalanceLabel,
                    BillingCurrentPeriodCredits,
                    BillingRolledOverCredits,
                    BillingBonusCredits,
                    BillingOtherCredits,
                    BillingIncludedCreditStatus,
                    ShowBillingIncludedPeriodBreakdown,
                    CurrentUser.Id,
                    BillingDisplayOrigin));
            _settings.Set(CloudLastBillingSnapshotAtSetting, DateTimeOffset.UtcNow.ToString("O"));
        }

        private void ApplyLastKnownCloudBillingDisplay(LastKnownCloudBillingDisplay cached)
        {
            _isCachedPlanDisplay = true;
            _hasVerifiedPlanDisplay = false;
            BillingPresentationMode = cached.PresentationMode;
            BillingTitle = cached.Title;
            BillingStatus = PrefixLastKnown(cached.Status);
            _billingPlanCode = string.Empty;
            BillingPlan = cached.Plan;
            OnPropertyChanged(nameof(PlanSummary));
            BillingManagement = cached.Management;
            // Older builds cached only rendered strings. Keep their date without
            // claiming renewal or granting access while the live status loads.
            const string legacyRenewal = "Renews ";
            BillingRenewal = cached.Management == "Managed by Apple App Store" &&
                cached.Renewal?.StartsWith(legacyRenewal, StringComparison.Ordinal) == true
                ? $"Billing period ends {cached.Renewal[legacyRenewal.Length..]}"
                : cached.Renewal ?? string.Empty;
            BillingWorkspaceAccess = cached.WorkspaceAccess;
            BillingAiAccess = cached.AiAccess;
            BillingBoardLimit = cached.BoardLimit;
            BillingTaskLimit = "Last known unavailable";
            ApplyStorageUsage(null);
            BillingCreditsRemaining = cached.CreditsRemaining;
            BillingIncludedCredits = cached.IncludedCredits;
            BillingIncludedBalance = cached.IncludedBalance;
            BillingIncludedBalanceLabel = cached.IncludedBalanceLabel;
            BillingCurrentPeriodCredits = cached.CurrentPeriodCredits;
            BillingRolledOverCredits = cached.RolledOverCredits;
            BillingBonusCredits = cached.BonusCredits;
            BillingOtherCredits = cached.OtherCredits;
            BillingIncludedCreditStatus = cached.IncludedCreditStatus;
            ShowBillingIncludedPeriodBreakdown = cached.ShowIncludedPeriodBreakdown;
            BillingPurchasedCredits = cached.PurchasedCredits;
            BillingUsedCredits = cached.UsedCredits;
            BillingReservedCredits = cached.ReservedCredits;
            // Cached presentation never authorizes management or purchase actions.
            ShowBillingManagement = false;
            ShowSubscriptionPlans = false;
            ShowCloudPlanComparison = false;
            CloudPlanComparisonPlans.Clear();
            ShowCreditPacks = false;
            CanPurchaseAiCreditPacks = false;
            AiCreditPackStatus = string.Empty;
            _isBackendUnavailable = false;
            _isCloudSignInRequired = false;
            RefreshWorkspaceDataModeStatus();
            OnPropertyChanged(nameof(ShowCloudBackendDiagnostics));
            OnPropertyChanged(nameof(CloudSignInButtonText));
            OnPropertyChanged(nameof(MicrosoftCloudSignInButtonText));
            OnPropertyChanged(nameof(AppleCloudSignInButtonText));
            OnPropertyChanged(nameof(ShowCloudSignIn));
            NotifySignInVisibility();
            RefreshBillingCommands();
        }

        private void MarkCloudSetupStarted()
        {
            if (!HasCloudSetupStarted)
            {
                _settings.Set(CloudSetupStartedAtSetting, DateTimeOffset.UtcNow.ToString("O"));
            }

            RefreshWorkspaceDataModeStatus();
            OnPropertyChanged(nameof(ShowCloudSignIn));
            NotifySignInVisibility();
            OnPropertyChanged(nameof(CloudSignInButtonText));
            OnPropertyChanged(nameof(MicrosoftCloudSignInButtonText));
            OnPropertyChanged(nameof(AppleCloudSignInButtonText));
            RefreshBillingCommands();
        }

        private void MarkCloudCheckoutStarted()
        {
            MarkCloudSetupStarted();
            _settings.Set(CloudCheckoutStartedAtSetting, DateTimeOffset.UtcNow.ToString("O"));
            RefreshWorkspaceDataModeStatus();
        }

        private void ClearCloudSetupStarted()
        {
            _settings.Set(CloudSetupStartedAtSetting, string.Empty);
            _settings.Set(CloudCheckoutStartedAtSetting, string.Empty);
            RefreshWorkspaceDataModeStatus();
            OnPropertyChanged(nameof(ShowCloudSignIn));
            NotifySignInVisibility();
            OnPropertyChanged(nameof(CloudSignInButtonText));
            OnPropertyChanged(nameof(MicrosoftCloudSignInButtonText));
            OnPropertyChanged(nameof(AppleCloudSignInButtonText));
            RefreshBillingCommands();
        }

        private void MarkKeepLocalAcknowledged()
        {
            _settings.Set(CloudKeepLocalAcknowledgedAtSetting, DateTimeOffset.UtcNow.ToString("O"));
        }

        private void ClearKeepLocalAcknowledged()
        {
            _settings.Set(CloudKeepLocalAcknowledgedAtSetting, string.Empty);
        }

        private void RefreshCloudMigrationInfoBarVisibility()
        {
            ShowCloudMigrationInfoBar = CloudMigrationActionTitle.Equals("Cloud workspace active", StringComparison.OrdinalIgnoreCase)
                ? _settings.Get(CloudWorkspaceActiveInfoDismissedForSetting, string.Empty) != GetCloudWorkspaceActiveDismissalKey()
                : !string.IsNullOrWhiteSpace(CloudMigrationStatus);
        }

        private void RefreshIdentityInfoBarVisibility()
        {
            if (string.IsNullOrWhiteSpace(IdentityStatus))
            {
                ShowIdentityInfoBar = false;
                return;
            }

            ShowIdentityInfoBar = IdentityStatus.Equals("Cloud account connected.", StringComparison.OrdinalIgnoreCase)
                ? _settings.Get(CloudAccountConnectedInfoDismissedForSetting, string.Empty) != GetCloudAccountConnectedDismissalKey()
                : true;
        }

        private void DismissCloudMigrationInfo()
        {
            if (!IsCloudMigrationInfoDismissible)
            {
                RefreshCloudMigrationInfoBarVisibility();
                return;
            }

            if (CloudMigrationActionTitle.Equals("Cloud workspace active", StringComparison.OrdinalIgnoreCase))
            {
                _settings.Set(CloudWorkspaceActiveInfoDismissedForSetting, GetCloudWorkspaceActiveDismissalKey());
            }

            ShowCloudMigrationInfoBar = false;
        }

        private void DismissIdentityStatus()
        {
            if (!IsIdentityStatusDismissible)
            {
                RefreshIdentityInfoBarVisibility();
                return;
            }

            if (IdentityStatus.Equals("Cloud account connected.", StringComparison.OrdinalIgnoreCase))
            {
                _settings.Set(CloudAccountConnectedInfoDismissedForSetting, GetCloudAccountConnectedDismissalKey());
            }

            ShowIdentityInfoBar = false;
        }

        private string GetCloudWorkspaceActiveDismissalKey()
        {
            var completedAt = _settings.Get("CloudMigration.CompletedAt", string.Empty);
            return string.IsNullOrWhiteSpace(completedAt) ? "cloud-active" : completedAt;
        }

        private string GetCloudAccountConnectedDismissalKey() =>
            CurrentUser == null ? string.Empty : CurrentUser.Id.ToString(CultureInfo.InvariantCulture);

        private void MarkCloudAccessReady(ClientBillingSnapshot snapshot)
        {
            if (!IsCloudWorkspaceEnabled || !snapshot.IsCloudStatus)
            {
                return;
            }

            if (snapshot.State is ClientBillingState.Active or ClientBillingState.CloudOpen || snapshot.HasWorkspaceAccess)
            {
                _settings.Set(CloudAccessReadyAtSetting, DateTimeOffset.UtcNow.ToString("O"));
                _settings.Set(CloudSetupStartedAtSetting, string.Empty);
                _settings.Set(CloudCheckoutStartedAtSetting, string.Empty);
                return;
            }

            if (snapshot.State != ClientBillingState.Unavailable)
            {
                _settings.Set(CloudAccessReadyAtSetting, string.Empty);
                _settings.Set(CloudWorkspaceActiveInfoDismissedForSetting, string.Empty);
                ClearKeepLocalAcknowledged();
            }
        }

        private async Task SaveLastAccountHintAsync(string[] scopes)
        {
            try
            {
                var account = await _graphAuthService.GetSignedInAccountAsync(scopes);
                if (!string.IsNullOrWhiteSpace(account))
                {
                    _settings.Set(CloudLastAccountHintSetting, account);
                }
            }
            catch
            {
                // Account hint is optional display/debug context; setup must not depend on it.
            }
        }

        private void ApplyUsage(BillingUsageSummaryDto? usage, BillingAiCreditsDto? aiCredits)
        {
            if (aiCredits is not null)
            {
                BillingCreditsRemaining = FormatCredits(aiCredits.TotalRemaining);
                BillingUsedCredits = FormatCredits(aiCredits.Used);
                BillingReservedCredits = FormatCredits(aiCredits.Reserved);
                var totalIncluded = aiCredits.TotalIncludedRemaining > 0
                    ? aiCredits.TotalIncludedRemaining
                    : aiCredits.MonthlyIncludedRemaining + aiCredits.RolledOverIncludedRemaining;
                var currentGranted = aiCredits.CurrentPeriodIncludedGranted > 0
                    ? aiCredits.CurrentPeriodIncludedGranted
                    : aiCredits.MonthlyIncludedAmount;
                BillingIncludedBalance = FormatCredits(totalIncluded);
                BillingIncludedBalanceLabel = aiCredits.AiEnabled ? "Included balance" : "Saved included credits";
                BillingCurrentPeriodCredits = $"{FormatCredits(aiCredits.MonthlyIncludedRemaining)} of {FormatCredits(currentGranted)}";
                BillingRolledOverCredits = FormatCredits(aiCredits.RolledOverIncludedRemaining);
                BillingBonusCredits = FormatCredits(aiCredits.BonusRemaining);
                BillingOtherCredits = FormatCredits(aiCredits.OtherRemaining);
                ShowBillingIncludedPeriodBreakdown = aiCredits.AiEnabled && currentGranted > 0;
                BillingIncludedCreditStatus = aiCredits.AiEnabled
                    ? BuildIncludedCreditStatus(aiCredits, currentGranted)
                    : totalIncluded > 0 && UsesHostedSignIn
                        ? "Saved included credits are available again when Personal is active."
                        : string.Empty;
                BillingIncludedCredits = aiCredits.AiEnabled
                    ? $"{FormatCredits(totalIncluded)} included credits available."
                    : totalIncluded > 0
                        ? $"{FormatCredits(totalIncluded)} saved included credits."
                        : "No included credits available.";
                BillingPurchasedCredits = aiCredits.PurchasedRemaining <= 0
                    ? "No purchased credits."
                    : $"{FormatCredits(aiCredits.PurchasedRemaining)} purchased credits. Purchased credits roll over until used.";
                return;
            }

            if (usage is null)
            {
                BillingCreditsRemaining = "Not metered";
                BillingIncludedCredits = "No active AI credit meter.";
                BillingIncludedBalance = "0";
                BillingIncludedBalanceLabel = "Included balance";
                BillingCurrentPeriodCredits = "0 of 0";
                BillingRolledOverCredits = "0";
                BillingBonusCredits = "0";
                BillingOtherCredits = "0";
                BillingIncludedCreditStatus = string.Empty;
                ShowBillingIncludedPeriodBreakdown = false;
                BillingPurchasedCredits = "No purchased credit wallet.";
                BillingUsedCredits = "0";
                BillingReservedCredits = "0";
                return;
            }

            BillingCreditsRemaining = FormatCredits(usage.Remaining);
            BillingUsedCredits = FormatCredits(usage.Used);
            BillingReservedCredits = FormatCredits(usage.Reserved);
            var monthly = usage.Breakdown?.MonthlyIncluded;
            var current = usage.Breakdown?.CurrentPeriodIncluded;
            var rolledOver = usage.Breakdown?.RolledOverIncluded;
            var purchased = usage.Breakdown?.PurchasedTopUp;
            BillingIncludedBalance = FormatCredits(monthly?.RemainingAmount ?? 0);
            BillingIncludedBalanceLabel = "Included balance";
            BillingCurrentPeriodCredits = current is null
                ? "Not yet available"
                : $"{FormatCredits(current.RemainingAmount)} of {FormatCredits(current.OriginalAmount)}";
            BillingRolledOverCredits = FormatCredits(rolledOver?.RemainingAmount ?? 0);
            BillingBonusCredits = FormatCredits(usage.Breakdown?.Promo.RemainingAmount ?? 0);
            BillingOtherCredits = FormatCredits(
                (usage.Breakdown?.AdminGrant.RemainingAmount ?? 0) + (usage.Breakdown?.Other.RemainingAmount ?? 0));
            ShowBillingIncludedPeriodBreakdown = current is not null;
            BillingIncludedCreditStatus = usage.PeriodEnd is DateTimeOffset nextGrant
                ? $"Next included credits on {nextGrant.LocalDateTime:MMM d, yyyy}."
                : string.Empty;
            BillingIncludedCredits = monthly is null
                ? "No included credits available."
                : $"{FormatCredits(monthly.RemainingAmount)} included credits available.";
            BillingPurchasedCredits = purchased is null
                ? "No purchased credits."
                : $"{FormatCredits(purchased.RemainingAmount)} purchased credits. Purchased credits roll over until used.";
        }

        private static string BuildIncludedCreditStatus(BillingAiCreditsDto aiCredits, int currentGranted)
        {
            var nextGrantAt = aiCredits.NextIncludedGrantAt ?? aiCredits.RefreshesAt;
            var nextGrantText = nextGrantAt is DateTimeOffset value
                ? $"Next {FormatCredits(currentGranted)} credits on {value.LocalDateTime:MMM d, yyyy}."
                : $"{FormatCredits(currentGranted)} credits are added each billing period.";
            return aiCredits.RolloverEnabled
                ? $"{nextGrantText} Unused included credits roll over."
                : nextGrantText;
        }

        private void ApplyStorageUsage(AttachmentStorageUsageDto? usage)
        {
            // A disabled Billing installation can report usage without a storage quota.
            if (usage is null)
            {
                ShowBillingStorageMeter = false;
                BillingStorageSummary = "Cloud attachment storage is not metered in this mode.";
                BillingStorageDetail = "Storage limits apply only to cloud attachments.";
                BillingStoragePercent = 0;
                return;
            }

            ShowBillingStorageMeter = true;
            OnPropertyChanged(nameof(ShowStoragePercentage));
            BillingStoragePercent = usage.PercentUsed;
            if (!usage.AttachmentsEnabled)
            {
                BillingStorageSummary = UsesHostedSignIn ? "Attachments unavailable on Free Cloud." : "Attachments unavailable";
                BillingStorageDetail = UsesHostedSignIn ? "Upgrade to Personal to upload and sync attachments."
                    : "Your server does not allow attachments for this account.";
                return;
            }

            var totalUsed = usage.UsedBytes + usage.ReservedBytes;
            if (!ShowStoragePercentage)
            {
                BillingStorageSummary = $"{FormatBytes(totalUsed)} used";
                BillingStorageDetail = "No storage quota is configured on this server.";
                BillingStoragePercent = 0;
                return;
            }

            BillingStorageSummary = $"{FormatBytes(totalUsed)} of {FormatBytes(usage.LimitBytes)} used";
            BillingStorageDetail = usage.ReservedBytes > 0
                ? $"{FormatBytes(usage.UsedBytes)} stored, {FormatBytes(usage.ReservedBytes)} pending uploads."
                : $"{FormatBytes(usage.AvailableBytes)} available.";
        }

        private bool CanMigrateLocalWorkspaceToCurrentCloudTier(
            LocalCloudMigrationAnalysis analysis,
            out string message)
        {
            var reason = CloudMigrationPreflight.GetBlockReason(analysis, _currentBillingSnapshot, ShowHostedPlanAction);
            message = reason is null ? string.Empty : reason + " Nothing has been moved by this attempt.";
            return reason is null;
        }

        private static string FormatManagement(ClientBillingSnapshot snapshot) => snapshot.Status?.ManagementMode switch
        {
            "app_store" => "Managed by Apple App Store",
            "play_store" => "Managed by Google Play",
            "portal" => "Managed on web",
            "complimentary" => "Complimentary access",
            "disabled" => "Billing disabled",
            null => snapshot.IsCloudStatus ? "Checkout available" : "Billing disabled",
            _ => snapshot.Status.ManagementMessage ?? "Managed by Billing"
        };

        private static bool IsNativeStoreManagementMode(BillingStatusDto? status) =>
            status?.ManagementMode is "app_store" or "play_store";

        private static string FormatPlanDisplayName(string planCode)
        {
            if (string.IsNullOrWhiteSpace(planCode))
            {
                return "No active plan";
            }

            if (planCode.Equals("free", StringComparison.OrdinalIgnoreCase))
            {
                return "Free Cloud";
            }

            if (!planCode.Contains('_') && !planCode.Contains('-'))
            {
                return planCode;
            }

            if (planCode.Equals("personal_monthly", StringComparison.OrdinalIgnoreCase))
            {
                return "Personal Monthly";
            }

            var words = planCode
                .Replace('-', '_')
                .Split('_', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if (words.Length == 0)
            {
                return planCode;
            }

            return string.Join(
                " ",
                words.Select(word => word.Length == 1
                    ? word.ToUpperInvariant()
                    : char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant()));
        }

        private static SettingsBillingPresentationMode ToPresentationMode(ClientBillingSnapshot snapshot) => snapshot.State switch
        {
            ClientBillingState.LocalOpen => SettingsBillingPresentationMode.Local,
            ClientBillingState.CloudOpen => SettingsBillingPresentationMode.CloudOpen,
            ClientBillingState.Active => SettingsBillingPresentationMode.Active,
            ClientBillingState.Required or ClientBillingState.PastDue => SettingsBillingPresentationMode.Locked,
            ClientBillingState.EnvironmentAccessDenied => SettingsBillingPresentationMode.EnvironmentAccessDenied,
            _ => SettingsBillingPresentationMode.Unavailable
        };

        private void ApplyCurrentUser(AuthUserDto? user)
        {
            if (CurrentUser?.Id != user?.Id)
            {
                if (user is not null && _deletionAccountId != user.Id) ResetDeletionRecovery();
                CloudActionMessage = string.Empty;
                ClearCloudWorkspaceDiscovery();
                ApplyBillingSnapshot(UnverifiedCloudBilling("Refresh to check this account's cloud plan."), persistLastKnown: false);
                BillingActionMessage = string.Empty;
                IdentityStatus = string.Empty;
            }
            CurrentUser = user;
            var identities = user?.Identities.ToList() ?? [];
            ReplaceCollection(LinkedIdentities, identities);
            var methods = identities.Select(identity => ToDisplayItem(identity, user?.CurrentIdentityId)).ToList();
            ReplaceCollection(LinkedIdentityItems, methods.Select(method => method with
            {
                ShowUnlink = UsesHostedSignIn || methods.Any(other => other.Id != method.Id && other.CanVerifyRemoval)
            }).ToList());
            OnPropertyChanged(nameof(CanUnlinkIdentity));
            UnlinkIdentityCommand.NotifyCanExecuteChanged();
            ReplaceCollection(
                VerifiedBillingEmailOptions,
                identities
                    .Where(identity => identity.EmailVerified && !string.IsNullOrWhiteSpace(identity.Email))
                    .Select(identity => identity.Email.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(email => email, StringComparer.OrdinalIgnoreCase)
                    .ToList());

            BillingEmailText = user == null
                ? "Not set"
                : string.IsNullOrWhiteSpace(user.BillingEmail)
                    ? user.Email
                    : user.BillingEmail;
            BillingEmailStatus = user == null
                ? string.Empty
                : VerifiedBillingEmailOptions.Any(email => email.Equals(BillingEmailText, StringComparison.OrdinalIgnoreCase))
                    ? "Used for receipts and billing notices."
                    : "Used for receipts and billing notices. This saved email is not currently a linked sign-in email.";
            RefreshWorkspaceDataModeStatus();
            RefreshIdentityInfoBarVisibility();
            OnPropertyChanged(nameof(CanChangeBillingEmail));
            OnPropertyChanged(nameof(ShowAccountDeletionCard));
            OnPropertyChanged(nameof(CanDeleteCloudAccount));
            OnPropertyChanged(nameof(CanSaveCloudBeforeAccountDeletion));
            OnPropertyChanged(nameof(HasMicrosoftIdentity));
            OnPropertyChanged(nameof(HasAppleIdentity));
            OnPropertyChanged(nameof(HasGoogleIdentity));
            OnPropertyChanged(nameof(ShowLinkMicrosoftIdentity));
            OnPropertyChanged(nameof(ShowLinkAppleIdentity));
            OnPropertyChanged(nameof(ShowLinkGoogleIdentity));
        }

        private void ClearCloudAccountState()
        {
            CloudActionMessage = string.Empty;
            _settings.Set(CloudSetupStartedAtSetting, string.Empty);
            _settings.Set(CloudCheckoutStartedAtSetting, string.Empty);
            _settings.Set(CloudAccessReadyAtSetting, string.Empty);
            _settings.Set(CloudLastAccountHintSetting, string.Empty);
            _settings.Set(CloudLastBillingSnapshotSetting, string.Empty);
            _settings.Set(CloudLastBillingSnapshotAtSetting, string.Empty);
            _settings.Set(CloudKeepLocalAcknowledgedAtSetting, string.Empty);
            _settings.Set(CloudWorkspaceActiveInfoDismissedForSetting, string.Empty);
            _settings.Set(CloudAccountConnectedInfoDismissedForSetting, string.Empty);
            _isBackendUnavailable = false;
            _isCloudSignInRequired = false;
            _hasCloudWorkspaceAccessFromSnapshot = false;
            ShowSetUpCloudWorkspace = false;
            ShowUseCloudWorkspace = false;
            ShowKeepLocalWorkspace = false;
            ShowSaveCloudWorkspacesLocally = false;
            RefreshWorkspaceDataModeStatus();
            OnPropertyChanged(nameof(ShowCloudSignIn));
            NotifySignInVisibility();
            OnPropertyChanged(nameof(CloudSignInButtonText));
            OnPropertyChanged(nameof(MicrosoftCloudSignInButtonText));
            OnPropertyChanged(nameof(AppleCloudSignInButtonText));
            OnPropertyChanged(nameof(ShowCloudBackendDiagnostics));
        }

        private async Task<bool> ApplyDeletedCloudAccountStateAsync(Func<bool> ownsAccount)
        {
            if (!ownsAccount()) return false;
            if (_dataModeService.IsCloudMode)
            {
                _settings.Set("WorkspaceSelection.CloudSelectedWorkspaceId", 0);
                await _dataModeService.SetModeAsync(WorkspaceDataMode.Local);
            }

            if (!ownsAccount()) return false;
            ClearCloudAccountState();
            ApplyCurrentUser(null);
            ApplyBillingSnapshot(ClientBillingSnapshot.LocalOpen(), persistLastKnown: false);
            _isCloudSignInRequired = true;
            RefreshWorkspaceDataModeStatus();
            OnPropertyChanged(nameof(ShowCloudSignIn));
            NotifySignInVisibility();
            OnPropertyChanged(nameof(CloudSignInButtonText));
            OnPropertyChanged(nameof(MicrosoftCloudSignInButtonText));
            OnPropertyChanged(nameof(AppleCloudSignInButtonText));
            OnPropertyChanged(nameof(ShowAccountDeletionCard));
            OnPropertyChanged(nameof(CanDeleteCloudAccount));
            OnPropertyChanged(nameof(CanSaveCloudBeforeAccountDeletion));
            RefreshBillingCommands();
            return true;
        }

        private UserIdentityDisplayItem ToDisplayItem(UserIdentityDto identity, int? currentIdentityId) =>
            new(
                identity.Id,
                FormatProviderDisplayName(identity.Provider),
                string.IsNullOrWhiteSpace(identity.Email) ? "No email shared" : identity.Email,
                identity.Id == currentIdentityId)
            {
                CanVerifyRemoval = IsVerificationProviderEnabled(identity.Provider)
            };

        private bool HasIdentityProvider(string provider) =>
            CountIdentityProvider(provider) > 0;

        private int CountIdentityProvider(string provider) =>
            LinkedIdentities.Count(identity => identity.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase));

        private static string FormatProviderDisplayName(string provider) =>
            provider.Equals("microsoft", StringComparison.OrdinalIgnoreCase) ? "Microsoft" :
            provider.Equals("apple", StringComparison.OrdinalIgnoreCase) ? "Apple" :
            provider.Equals("google", StringComparison.OrdinalIgnoreCase) ? "Google" :
            FormatPlanDisplayName(provider);

        private static void ReplaceCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> values)
        {
            target.Clear();
            foreach (var value in values)
            {
                target.Add(value);
            }
        }

        private string FormatBillingError(Exception ex)
        {
            if (ex is KanbanApiException apiException)
            {
                if (!ShowHostedPlanAction && (apiException.StatusCode == System.Net.HttpStatusCode.PaymentRequired
                    || apiException.StatusCode == System.Net.HttpStatusCode.Conflict && apiException.Code == "quota_exceeded"))
                    return CloudAccessMessages.ForServer(apiException.Feature, apiException.Code, apiException.BillingState, apiException.Message);

                if (apiException.Code == "billing_already_active")
                {
                    return "This account already has an active subscription. Manage billing or refresh access before starting another checkout.";
                }

                return apiException.Feature switch
                {
                    "workspace_access" => "Subscribe to use cloud workspace before buying add-ons.",
                    "max_workspaces" => "Free Cloud includes 1 workspace. Delete the existing cloud workspace or subscribe to Personal before moving local workspaces to cloud.",
                    "max_boards" => "Your cloud board limit would be exceeded. Free Cloud includes 3 boards; refresh your plan or choose Personal.",
                    "max_tasks" => "Your cloud task limit would be exceeded. Free Cloud includes 75 tasks total; refresh your plan or choose Personal.",
                    "max_lists" => "Free Cloud includes 3 lists. Subscribe to Personal before moving this local workspace to cloud.",
                    "max_list_items" => "Free Cloud includes 30 list items. Subscribe to Personal before moving this local workspace to cloud.",
                    "attachments.enabled" => "Attachments are not included on Free Cloud. Subscribe to Personal before moving local attachments to cloud.",
                    "ai_credits" => "You're out of AI credits. Buy more credits to continue.",
                    "ai_assistant" => "AI Assistant is not included with this plan.",
                    _ => apiException.Message
                };
            }

            return ex.Message;
        }

        private sealed record LastKnownCloudBillingDisplay(
            SettingsBillingPresentationMode PresentationMode,
            string Title,
            string Status,
            string Plan,
            string Management,
            string Renewal,
            string WorkspaceAccess,
            string AiAccess,
            string BoardLimit,
            string CreditsRemaining,
            string IncludedCredits,
            string PurchasedCredits,
            string UsedCredits,
            string ReservedCredits,
            bool ShowBillingManagement,
            string IncludedBalance = "0",
            string IncludedBalanceLabel = "Included balance",
            string CurrentPeriodCredits = "0 of 0",
            string RolledOverCredits = "0",
            string BonusCredits = "0",
            string OtherCredits = "0",
            string IncludedCreditStatus = "",
            bool ShowIncludedPeriodBreakdown = false,
            int? AccountId = null,
            string? BackendOrigin = null);

        private string _discoveryFeedback = string.Empty;
        // Use the same resolved endpoint as the API registration, including local HTTPS overrides.
        private string BillingDisplayOrigin => new Uri(CloudBackendUrl, UriKind.Absolute).AbsoluteUri.TrimEnd('/');

        private static ClientBillingSnapshot UnverifiedCloudBilling(string message) => new(
            ClientBillingState.Unavailable, "Cloud plan unavailable", message,
            null, null, null, null, null, [], [], true, false, false, 0, 0, 0);

        public sealed record UserIdentityDisplayItem(
            int Id,
            string ProviderName,
            string Email,
            bool IsCurrentSessionIdentity)
        {
            public bool CanVerifyRemoval { get; init; }
            public bool ShowUnlink { get; init; }
        }

        private void RefreshBillingCommands()
        {
            (RefreshBillingStatusCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (SignInCloudWorkspaceCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (SignInAppleCloudWorkspaceCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (SignInGoogleCloudWorkspaceCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (LinkMicrosoftIdentityCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (LinkAppleIdentityCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (LinkGoogleIdentityCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (SignOutCloudAccountCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            UnlinkIdentityCommand.NotifyCanExecuteChanged();
            (ManageBillingCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            StartBillingCheckoutCommand.NotifyCanExecuteChanged();
            (SetUpCloudWorkspaceCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (KeepLocalWorkspaceCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            SaveCloudWorkspacesLocallyCommand.NotifyCanExecuteChanged();
            UseCloudWorkspaceCommand.NotifyCanExecuteChanged();
        }

        internal static string FormatAuthError(Exception ex)
        {
            if (ex is CloudEnvironmentAccessDeniedException)
            {
                return CloudEnvironmentAccessDeniedException.SafeMessage;
            }

            if (ex is KanbanApiException { Code: "identity_link_conflict" })
            {
                return "That sign-in method is already linked to another Kanban account. Sign in with that account, or unlink it there before linking it here.";
            }

            if (ex is KanbanApiException { Code: "account_link_required" })
            {
                return "An account already uses this verified email. Sign in with an existing method, then link Google in your account settings.";
            }

            if (ex is KanbanApiException { Code: "last_identity" })
            {
                return "Add another sign-in method before removing this one.";
            }

            if (ex is KanbanApiException { Code: "identity_reauthentication_required" })
            {
                return "Verify with another linked sign-in method before removing this one.";
            }

            if (ex is KanbanApiException { Code: "identity_reauthentication_expired" })
            {
                return "Identity verification expired. Verify again before removing this sign-in method.";
            }

            if (ex is KanbanApiException { Code: "identity_reauthentication_wrong_identity" })
            {
                return "Use a different linked sign-in method to verify this removal.";
            }

            if (ex is KanbanApiException { Code: "identity_reauthentication_invalid" or "identity_unlink_conflict" })
            {
                return "Identity verification could not be accepted. Refresh the account and try again.";
            }

            if (ex is KanbanApiException apiException && !string.IsNullOrWhiteSpace(apiException.Message))
            {
                return apiException.Message;
            }

            if (ex is TimeoutException || ex is TaskCanceledException && ex.Message.Contains("HttpClient.Timeout", StringComparison.OrdinalIgnoreCase))
            {
                return "OneDrive did not finish the backup in time. Check your connection and try again.";
            }

            if (ex is OperationCanceledException)
            {
                return "OneDrive backup was canceled.";
            }

            var message = ex.Message;
            if (message.Contains("HttpClient.Timeout", StringComparison.OrdinalIgnoreCase))
            {
                return "OneDrive did not finish the backup in time. Check your connection and try again.";
            }
            if (message.Contains("msal", StringComparison.OrdinalIgnoreCase))
            {
                return "Microsoft sign-in was unavailable. Confirm the Entra app has the WAM broker redirect and http://localhost fallback redirect configured.";
            }

            if (message.Contains("Only loopback redirect uri is supported", StringComparison.OrdinalIgnoreCase)
                || message.Contains("AADSTS50011", StringComparison.OrdinalIgnoreCase)
                || message.Contains("redirect URI", StringComparison.OrdinalIgnoreCase))
            {
                return "Microsoft sign-in redirect is not configured. Add http://localhost for browser fallback and the ms-appx-web broker URI for WAM in the Entra app registration.";
            }

            return message;
        }

        private static string GetIdentityStatusSeverity(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return "Informational";
            }

            if (message.Contains("already linked", StringComparison.OrdinalIgnoreCase)
                || message.Contains("could not", StringComparison.OrdinalIgnoreCase)
                || message.Contains("failed", StringComparison.OrdinalIgnoreCase)
                || message.Contains("try again", StringComparison.OrdinalIgnoreCase)
                || message.Contains("configure", StringComparison.OrdinalIgnoreCase)
                || message.Contains("unavailable", StringComparison.OrdinalIgnoreCase))
            {
                return "Warning";
            }

            return "Informational";
        }

        internal static string FormatBytes(long bytes)
        {
            string[] suffixes = ["B", "KB", "MB", "GB"];
            var size = (double)Math.Max(0, bytes);
            var suffix = 0;
            while (size >= 1024 && suffix < suffixes.Length - 1)
            {
                size /= 1024;
                suffix++;
            }

            return $"{size:0.#} {suffixes[suffix]}";
        }

        private static string FormatCredits(int credits)
            => credits >= int.MaxValue / 2 ? "unlimited" : credits.ToString("N0");

        public sealed record CloudPlanBenefit(string Text, bool IsIncluded);

        public sealed record CloudBillingPlanDisplayItem(
            string PlanCode,
            string DisplayName,
            string TierLabel,
            string PriceText,
            IReadOnlyList<CloudPlanBenefit> Benefits,
            bool IsCurrentPlan,
            bool IsUpgradePlan,
            bool ShowCheckoutButton,
            string CheckoutButtonText,
            bool CheckoutAvailable,
            string CheckoutUnavailableReason,
            BillingPlanOption? CheckoutPlan)
        {
            public IReadOnlyList<string> BenefitLines => Benefits.Select(benefit => benefit.Text).ToArray();

            public bool ShowCurrentBadge => IsCurrentPlan;

            public bool ShowCheckoutUnavailableReason =>
                ShowCheckoutButton && !CheckoutAvailable && !string.IsNullOrWhiteSpace(CheckoutUnavailableReason);
        }
    }
}
