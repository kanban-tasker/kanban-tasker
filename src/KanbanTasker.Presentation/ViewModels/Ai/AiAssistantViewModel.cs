using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.Configuration;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class AiAssistantViewModel : Observable
{
    private const string UserRole = "user";
    private const string AssistantRole = "assistant";
    private const string InitialQuoteStatus = "Estimate credits before sending larger requests.";
    private const string DefaultQuoteStatus = "Estimate a prompt to see the projected credit balance.";
    public const string AssistantPendingRole = "assistant_pending";

    private readonly KanbanApiClient _apiClient;
    private readonly IApiAccessTokenProvider? _navigationTokens;
    private readonly IAiAssistantService _localAiAssistantService;
    private readonly IAiToolExecutor _localAiToolExecutor;
    private readonly ILocalOpenAiCredentialService _localOpenAiCredentialService;
    private readonly IConfiguration _configuration;
    private readonly IClientBillingService _billingService;
    private readonly IBackendSessionService _backendSessionService;
    private readonly IBillingCheckoutReturnCoordinator _billingCheckoutReturnCoordinator;
    private readonly INavigationService _navigationService;
    private readonly IAiWorkspaceContextProvider _workspaceContextProvider;
    private readonly IWorkspaceSelectionService _workspaceSelectionService;
    private readonly ITaskActivityRefreshNotifier _taskActivityRefreshNotifier;
    private readonly IClientAiConversationStore _conversationStore;
    private BillingUsageQuoteResponseDto? _currentQuote;
    private string? _quoteSignature;
    private BillingUsageSummaryDto? _usage;
    private BillingAiCreditsDto? _aiCredits;
    private string _prompt = string.Empty;
    private string _status = "Ask Kora to inspect or update your board.";
    private string _quoteStatus = InitialQuoteStatus;
    private bool _isBusy;
    private bool _isBillingBusy;
    private bool _hasQuote;
    private bool _isQuoteStale;
    private bool _showRemoteBilling;
    private bool _showCreditPacks;
    private bool _isAssistantThinking;
    private string _assistantActivityText = "Thinking through the board...";
    private AiBillingPresentationMode _presentationMode = AiBillingPresentationMode.Local;
    private int _pendingReservedCredits;
    private string? _pendingCheckoutReturnStatus;
    private bool _suppressQuoteStale;
    private ClientAiWorkspaceContextOption _selectedContext = ClientAiWorkspaceContextOption.AllBoards;
    private CancellationTokenSource? _activeRequestCts;
    private AiConversationSummaryDto? _selectedConversation;
    private bool _isConversationLoading;
    private readonly Dictionary<AiConversationSummaryDto, KoraRequestOwner> _conversationOwners = new();
    private readonly Dictionary<AiPendingActionItem, (KoraRequestOwner Owner, long? ConversationId)> _actionOwners = new();
    public AiHistoryWindowCollection<AiConversationSummaryDto> ConversationPages { get; } = new(item => item.Id);
    private KoraRequestOwner? _conversationPageOwner;
    private int? _conversationPageWorkspaceId;

    public AiAssistantViewModel(
        KanbanApiClient apiClient,
        IAiAssistantService localAiAssistantService,
        IAiToolExecutor localAiToolExecutor,
        ILocalOpenAiCredentialService localOpenAiCredentialService,
        IConfiguration configuration,
        IClientBillingService billingService,
        IBillingCheckoutReturnCoordinator billingCheckoutReturnCoordinator,
        INavigationService navigationService,
        IAiWorkspaceContextProvider workspaceContextProvider,
        IWorkspaceSelectionService workspaceSelectionService,
        ITaskActivityRefreshNotifier taskActivityRefreshNotifier,
        IClientAiConversationStore conversationStore,
        IBackendSessionService backendSessionService,
        ISettingsService? settingsService = null,
        IApiAccessTokenProvider? navigationTokens = null)
    {
        _apiClient = apiClient;
        _navigationTokens = navigationTokens;
        _localAiAssistantService = localAiAssistantService;
        _localAiToolExecutor = localAiToolExecutor;
        _localOpenAiCredentialService = localOpenAiCredentialService;
        _configuration = configuration;
        _billingService = billingService;
        _backendSessionService = backendSessionService;
        _billingCheckoutReturnCoordinator = billingCheckoutReturnCoordinator;
        _navigationService = navigationService;
        _workspaceContextProvider = workspaceContextProvider;
        _workspaceSelectionService = workspaceSelectionService;
        _taskActivityRefreshNotifier = taskActivityRefreshNotifier;
        _conversationStore = conversationStore;
        _exchangeRecovery = new(settingsService, configuration["Backend:BaseUrl"] ?? string.Empty);
        InitializeExchangeRecovery();
        InitializeHistoryPaging();
        LoadMoreConversationsCommand = new AsyncRelayCommand(LoadMoreConversationsAsync, () => ConversationPages.CanLoadMore);
        LoadPreviousConversationsCommand = new AsyncRelayCommand(LoadPreviousConversationsAsync, () => ConversationPages.CanLoadPrevious);
        RefreshConversationsCommand = new AsyncRelayCommand(RefreshConversationsAsync, () => !ConversationPages.IsLoading);
        ConversationPages.PropertyChanged += (_, _) =>
        {
            LoadMoreConversationsCommand.NotifyCanExecuteChanged();
            LoadPreviousConversationsCommand.NotifyCanExecuteChanged();
            RefreshConversationsCommand.NotifyCanExecuteChanged();
            (NewChatCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(HasNoConversations));
            OnPropertyChanged(nameof(IsInitialConversationLoading));
            OnPropertyChanged(nameof(IsConversationPageLoading));
            OnPropertyChanged(nameof(ConversationEmptyTitle));
            OnPropertyChanged(nameof(ConversationEmptyDescription));
            OnPropertyChanged(nameof(ConversationWindowStatus));
        };
        ConversationPages.WindowChanging += () => ConversationWindowChanging?.Invoke();
        ConversationPages.WindowChanged += () => ConversationWindowChanged?.Invoke();
        ConversationPages.PropertyChanged += (_, _) => ObserveHistoryAuthority(ConversationPages.IsAccessDenied);
        SendCommand = new AsyncRelayCommand(SendAsync, () => CanSendPrompt);
        EstimateCommand = new AsyncRelayCommand(EstimateAsync, () => ShowEstimateButton && !IsBusy && !string.IsNullOrWhiteSpace(Prompt));
        RefreshBillingCommand = new AsyncRelayCommand(RefreshBillingAsync, () => !IsBillingBusy);
        NewChatCommand = new AsyncRelayCommand(NewChatAsync, () => !IsConversationLoading && !IsBusy && !ConversationPages.IsLoading);
        SelectConversationCommand = new AsyncRelayCommand<AiConversationSummaryDto>(SelectConversationAsync, conversation => conversation is not null && !IsConversationLoading && !IsBusy);
        DeleteConversationCommand = new AsyncRelayCommand<AiConversationSummaryDto>(DeleteConversationAsync, conversation => conversation is not null && !IsConversationLoading && !IsBusy);
        DeleteCloudHistoryCommand = new AsyncRelayCommand<ClientBillingAccountContext>(DeleteCloudHistoryAsync, _ => ShowCloudHistoryPrivacyAction && !IsConversationLoading && !IsBusy);
        OpenSettingsCommand = new KanbanTasker.Shared.Base.RelayCommand(OpenSettings);
        OpenAccountPlanCommand = new KanbanTasker.Shared.Base.RelayCommand(() =>
            _navigationService.NavigateTo(NavigationPageKeys.AccountPlanPage,
                _backendSessionService.UsesServerSignIn ? AccountPlanSection.Account : AccountPlanSection.Plan));
        StartCreditCheckoutCommand = new AsyncRelayCommand<BillingPlanOption>(StartCreditCheckoutAsync, plan => plan is not null && ShowCreditPacks && !IsBillingBusy);
        ApplyPendingActionCommand = new AsyncRelayCommand<AiPendingActionItem>(ApplyPendingActionAsync, action => action is not null && !IsBusy && !action.IsBusy && !action.IsApplied);
        _isCheckingCloudAccess = IsCloudMode();
        PresentationMode = IsCloudMode()
            ? AiBillingPresentationMode.Unavailable
            : AiBillingPresentationMode.Local;
        ContextOptions.Add(ClientAiWorkspaceContextOption.AllBoards);
        InitializeContextPaging();
        Messages.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasMessages));
            OnPropertyChanged(nameof(HasMessagesOrHistory));
            OnPropertyChanged(nameof(HasNoMessages));
        };
        RefreshStatus();
        _pendingCheckoutReturnStatus = _billingCheckoutReturnCoordinator.ConsumeStatusMessage();
        if (!string.IsNullOrWhiteSpace(_pendingCheckoutReturnStatus))
        {
            ShowInteractionNotice(Status = _pendingCheckoutReturnStatus);
        }

        _ = LoadContextOptionsAsync();
        _ = RefreshRegionalAvailabilityAsync();
        _ = RefreshBillingAsync();
        _ = LoadConversationsAsync();
    }

    public ObservableCollection<AiChatMessageItem> Messages { get; } = [];
    public ObservableCollection<AiPendingActionItem> PendingActions { get; } = [];
    public ObservableCollection<AiConversationSummaryDto> Conversations => ConversationPages.Items;
    public IAsyncRelayCommand LoadMoreConversationsCommand { get; }
    public IAsyncRelayCommand LoadPreviousConversationsCommand { get; }
    public IAsyncRelayCommand RefreshConversationsCommand { get; }
    public ObservableCollection<BillingPlanOption> CreditPacks { get; } = [];
    public ObservableCollection<ClientAiWorkspaceContextOption> ContextOptions { get; } = [];
    public ICommand SendCommand { get; }
    public ICommand EstimateCommand { get; }
    public ICommand RefreshBillingCommand { get; }
    public ICommand NewChatCommand { get; }
    public IAsyncRelayCommand<AiConversationSummaryDto> SelectConversationCommand { get; }
    public IAsyncRelayCommand<AiConversationSummaryDto> DeleteConversationCommand { get; }
    public IAsyncRelayCommand DeleteCloudHistoryCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand OpenAccountPlanCommand { get; }
    public string AccountActionLabel => _backendSessionService.UsesServerSignIn ? "View account" : "View plans";
    public IAsyncRelayCommand<BillingPlanOption> StartCreditCheckoutCommand { get; }
    public IAsyncRelayCommand<AiPendingActionItem> ApplyPendingActionCommand { get; }

    public event Action<bool>? ScrollToBottomRequested;

    public AiConversationSummaryDto? SelectedConversation
    {
        get => _selectedConversation;
        private set
        {
            if (SetProperty(ref _selectedConversation, value))
            {
                OnPropertyChanged(nameof(SelectedConversationId));
                NotifyExchangeRecovery();
            }
        }
    }

    public long? SelectedConversationId => SelectedConversation?.Id;

    public bool HasMessages => Messages.Count > 0;

    public bool HasNoMessages => !HasMessages && !HasPagedHistory;

    public bool HasMessagesOrHistory => HasMessages || HasPagedHistory;

    public bool HasConversations => Conversations.Count > 0;

    public bool HasNoConversations => !HasConversations && !ConversationPages.IsLoading && !ConversationPages.HasError;

    public bool IsInitialConversationLoading => !HasConversations && ConversationPages.IsLoading;

    public bool IsConversationPageLoading => HasConversations && ConversationPages.IsLoading && !_isRefreshingCompletedExchange;

    public string ConversationEmptyTitle => ConversationPages.IsPlanRestricted ? "Chat history" : "No chats yet";

    public string ConversationEmptyDescription => ConversationPages.IsPlanRestricted
        ? _backendSessionService.UsesServerSignIn
            ? "Chat history is unavailable for this account."
            : "Cloud chat history is available with the Personal plan."
        : "Start a chat to keep Kora history here.";

    public bool IsConversationLoading
    {
        get => _isConversationLoading;
        private set
        {
            if (SetProperty(ref _isConversationLoading, value))
            {
                (NewChatCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                SelectConversationCommand.NotifyCanExecuteChanged();
                DeleteConversationCommand.NotifyCanExecuteChanged();
                DeleteCloudHistoryCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public ClientAiWorkspaceContextOption SelectedContext
    {
        get => _selectedContext;
        set
        {
            var next = value ?? ClientAiWorkspaceContextOption.AllBoards;
            if (ReferenceEquals(_selectedContext, next))
            {
                return;
            }

            var contextChanged = _selectedContext.BoardId != next.BoardId;
            if (SetProperty(ref _selectedContext, next))
            {
                if (contextChanged)
                {
                    ResetQuoteForNextPrompt("Context changed. Estimate again before sending.");
                }

                NotifySelectedContextChanged();
            }
        }
    }

    public void NotifyResponseCopied()
    {
        Status = "Response copied.";
    }

    public int SelectedContextKey
    {
        get => SelectedContext.SelectionKey;
        set
        {
            if (_reconcilingContextOptions) return;
            var next = ContextOptions.FirstOrDefault(option => option.SelectionKey == value)
                ?? ContextOptions.FirstOrDefault(option => option.IsAllBoards)
                ?? ClientAiWorkspaceContextOption.AllBoards;
            SelectedContext = next;
        }
    }

    public string SelectedContextName => SelectedContext.Name;

    public string ContextHelpText => SelectedContext.IsAllBoards
        ? "Kora can use every active board in this workspace."
        : $"Kora will focus on {SelectedContext.Name}.";

    private void NotifySelectedContextChanged()
    {
        OnPropertyChanged(nameof(SelectedContext));
        OnPropertyChanged(nameof(SelectedContextName));
        OnPropertyChanged(nameof(SelectedContextKey));
        OnPropertyChanged(nameof(ContextHelpText));
    }

    public string Prompt
    {
        get => _prompt;
        set
        {
            if (SetProperty(ref _prompt, value))
            {
                if (!_suppressQuoteStale)
                {
                    MarkQuoteStale();
                }

                RefreshInputCommands();
                ApplyPendingActionCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value)) OnPropertyChanged(nameof(AssistantStatusText));
        }
    }

    private bool _isCheckingCloudAccess;
    public bool IsCheckingCloudAccess
    {
        get => _isCheckingCloudAccess;
        private set
        {
            if (!SetProperty(ref _isCheckingCloudAccess, value)) return;
            OnPropertyChanged(nameof(AssistantStatusText));
            OnPropertyChanged(nameof(ShowAssistantUnavailableCard));
            OnPropertyChanged(nameof(ShowRefreshAccess));
            OnPropertyChanged(nameof(ShowCloudHistoryPrivacyAction));
            DeleteCloudHistoryCommand.NotifyCanExecuteChanged();
        }
    }

    public string AssistantStatusText => IsCheckingCloudAccess ? "Checking cloud access…" : Status;

    private string _interactionNotice = string.Empty;
    private long _interactionNoticeRevision;
    private long? _billingNoticeRevision;
    public string InteractionNotice => _interactionNotice;
    public bool HasInteractionNotice => !string.IsNullOrEmpty(_interactionNotice);

    public void ShowInteractionNotice(string message)
    {
        _interactionNotice = message;
        _interactionNoticeRevision++;
        OnPropertyChanged(nameof(InteractionNotice));
        OnPropertyChanged(nameof(HasInteractionNotice));
    }

    public string QuoteStatus
    {
        get => _quoteStatus;
        set
        {
            if (SetProperty(ref _quoteStatus, value))
            {
                OnPropertyChanged(nameof(ShowQuoteStatus));
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RefreshInputCommands();
                (NewChatCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                SelectConversationCommand.NotifyCanExecuteChanged();
                DeleteConversationCommand.NotifyCanExecuteChanged();
                DeleteCloudHistoryCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsBillingBusy
    {
        get => _isBillingBusy;
        set
        {
            if (SetProperty(ref _isBillingBusy, value))
            {
                (RefreshBillingCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
                StartCreditCheckoutCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool ShowRemoteBilling
    {
        get => _showRemoteBilling;
        private set
        {
            if (SetProperty(ref _showRemoteBilling, value))
                OnPropertyChanged(nameof(ShowRefreshAccess));
        }
    }

    public AiBillingPresentationMode PresentationMode
    {
        get => _presentationMode;
        private set
        {
            if (SetProperty(ref _presentationMode, value))
            {
                OnPropertyChanged(nameof(ShowLocalAssistantCard));
                OnPropertyChanged(nameof(ShowCloudOpenCard));
                OnPropertyChanged(nameof(ShowCreditWallet));
                OnPropertyChanged(nameof(RegionalNotice));
                OnPropertyChanged(nameof(ShowQuotePanel));
                OnPropertyChanged(nameof(ShowEstimateButton));
                OnPropertyChanged(nameof(ShowAssistantUnavailableCard));
                OnPropertyChanged(nameof(ShowRefreshAccess));
                OnPropertyChanged(nameof(ShowCloudHistoryPrivacyAction));
                OnPropertyChanged(nameof(LocalAssistantStatusText));
                OnPropertyChanged(nameof(HasLocalAiKey));
                RefreshCreditDisplay();
                DeleteCloudHistoryCommand.NotifyCanExecuteChanged();
                StartCreditCheckoutCommand.NotifyCanExecuteChanged();
                RefreshInputCommands();
            }
        }
    }

    public bool HasLocalAiKey => !IsCloudMode() && _localOpenAiCredentialService.HasApiKey();

    public bool ShowLocalAssistantCard => PresentationMode == AiBillingPresentationMode.Local && !HasLocalAiKey;

    public bool ShowCloudOpenCard => PresentationMode == AiBillingPresentationMode.CloudOpen;

    public bool ShowCreditWallet => PresentationMode == AiBillingPresentationMode.Metered;

    public bool ShowQuotePanel => PresentationMode == AiBillingPresentationMode.Metered;

    public bool ShowEstimateButton => PresentationMode == AiBillingPresentationMode.Metered;

    public bool ShowRefreshAccess => _backendSessionService.UsesServerSignIn && IsCloudMode()
        && !ShowRemoteBilling && ShowAssistantUnavailableCard;

    public bool ShowAssistantUnavailableCard => !IsCheckingCloudAccess
        && PresentationMode is AiBillingPresentationMode.Locked or AiBillingPresentationMode.Unavailable;

    public bool ShowCloudHistoryPrivacyAction => IsCloudMode() && ShowAssistantUnavailableCard;

    public bool ShowCreditPacks
    {
        get => _showCreditPacks && IsRegionAvailable;
        private set
        {
            if (SetProperty(ref _showCreditPacks, value))
            {
                StartCreditCheckoutCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsAssistantThinking
    {
        get => _isAssistantThinking;
        private set => SetProperty(ref _isAssistantThinking, value);
    }

    public string AssistantActivityText
    {
        get => _assistantActivityText;
        private set
        {
            if (SetProperty(ref _assistantActivityText, value))
            {
                UpdatePendingAssistantMessage(value);
            }
        }
    }

    public bool HasQuote
    {
        get => _hasQuote;
        private set
        {
            if (SetProperty(ref _hasQuote, value))
            {
                OnPropertyChanged(nameof(ShowQuoteStatus));
            }
        }
    }

    public bool IsQuoteStale
    {
        get => _isQuoteStale;
        private set
        {
            if (SetProperty(ref _isQuoteStale, value))
            {
                OnPropertyChanged(nameof(ShowQuoteStatus));
            }
        }
    }

    public bool HasPendingHold => CurrentCreditTransition?.HasHold ?? PendingReservedCredits > 0;

    public int PendingReservedCredits
    {
        get => _pendingReservedCredits;
        private set
        {
            if (SetProperty(ref _pendingReservedCredits, value))
            {
                OnPropertyChanged(nameof(HasPendingHold));
                RefreshCreditDisplay();
            }
        }
    }

    public string CreditsRemainingText => CurrentCreditTransition?.Remaining ?? (_usage is null && _aiCredits is null
        ? "No credits loaded"
        : $"{FormatCredits(GetVisibleCreditsRemaining())} credits remaining");

    public string CreditsUsedText => CurrentCreditTransition?.Used ?? (_usage is null && _aiCredits is null
        ? "Used 0"
        : $"Used {FormatCredits(_aiCredits?.Used ?? _usage?.Used ?? 0)}");

    public string CreditsReservedText => CurrentCreditTransition?.Reserved ?? (_usage is null && _aiCredits is null
        ? "Reserved 0"
        : $"Reserved {FormatCredits((_aiCredits?.Reserved ?? _usage?.Reserved ?? 0) + PendingReservedCredits)}");

    public string IncludedCreditsText
    {
        get
        {
            if (_aiCredits is not null)
            {
                if (_aiCredits.MonthlyIncludedAmount <= 0)
                {
                    return ShowRemoteBilling ? "No included credits loaded." : "Local AI is not metered.";
                }

                var totalIncluded = _aiCredits.TotalIncludedRemaining > 0
                    ? _aiCredits.TotalIncludedRemaining
                    : _aiCredits.MonthlyIncludedRemaining + _aiCredits.RolledOverIncludedRemaining;
                var nextGrantAt = _aiCredits.NextIncludedGrantAt ?? _aiCredits.RefreshesAt;
                var nextGrant = nextGrantAt is DateTimeOffset value
                    ? $" Next included credits arrive {value.LocalDateTime:MMM d}."
                    : string.Empty;
                return $"{FormatCredits(totalIncluded)} included balance.{nextGrant}";
            }

            var monthly = _usage?.Breakdown?.MonthlyIncluded;
            if (monthly is null)
            {
                return ShowRemoteBilling ? "No included credits loaded." : "Local AI is not metered.";
            }

            var usageRefresh = _usage?.PeriodEnd is DateTimeOffset periodEnd
                ? $" Next included credits arrive {periodEnd.LocalDateTime:MMM d}."
                : string.Empty;
            return $"{FormatCredits(monthly.RemainingAmount)} included balance.{usageRefresh}";
        }
    }

    public string PurchasedCreditsText
    {
        get
        {
            if (_aiCredits is not null)
            {
                if (_aiCredits.PurchasedRemaining <= 0)
                {
                    return ShowRemoteBilling ? "No purchased credits yet." : "No paid credit wallet in local mode.";
                }

                return $"{FormatCredits(_aiCredits.PurchasedRemaining)} purchased credits. Purchased credits roll over until used.";
            }

            var purchased = _usage?.Breakdown?.PurchasedTopUp;
            if (purchased is null || purchased.RemainingAmount <= 0)
            {
                return ShowRemoteBilling ? "No purchased credits yet." : "No paid credit wallet in local mode.";
            }

            return $"{FormatCredits(purchased.RemainingAmount)} purchased credits. Purchased credits roll over until used.";
        }
    }

    public string PendingHoldText => CurrentCreditTransition?.Hold ?? (PendingReservedCredits > 0
        ? $"Pending hold {FormatCredits(PendingReservedCredits)}"
        : string.Empty);

    public bool IsOutOfAiCredits =>
        PresentationMode == AiBillingPresentationMode.Metered
        && (_usage is not null || _aiCredits is not null)
        && GetVisibleCreditsRemaining() <= 0;

    public bool ShowNoAiCreditsWarning => IsRegionAvailable && IsOutOfAiCredits;

    public bool CanStartAiRequest =>
        !IsBusy
        && (!IsCloudMode() || !_historyAuthorityDenied)
        && !IsOutOfAiCredits
        && PresentationMode is AiBillingPresentationMode.Local or AiBillingPresentationMode.CloudOpen or AiBillingPresentationMode.Metered;

    public bool CanSendPrompt => CanStartAiRequest && !HasUnresolvedExchange && !string.IsNullOrWhiteSpace(Prompt);

    public bool HasPendingActions => PendingActions.Count > 0;

    public string NoAiCreditsMessage => _backendSessionService.UsesServerSignIn
        ? "No AI credits are available for this account. Contact your server administrator."
        : CreditPacks.Count > 0
        ? "You're out of AI credits. Buy a credit pack to keep using hosted AI."
        : "You're out of AI credits. Open Account & plan to refresh billing or add credits.";

    public string LocalAssistantStatusText => IsCloudMode()
        ? string.Empty
        : HasLocalAiKey
            ? "Ready to answer from your local workspace."
            : "Add your OpenAI key in Settings to use local AI.";

    public string QuoteTitle => _currentQuote is null
        ? "No estimate yet"
        : $"Estimated—up to {FormatCredits(_currentQuote.EstimatedQuantity)} credits";

    public string QuoteBreakdown
    {
        get
        {
            if (_currentQuote is null)
            {
                return DefaultQuoteStatus;
            }

            var projected = Math.Max(0, _currentQuote.AvailableQuantity - _currentQuote.EstimatedQuantity);
            return $"Balance after send: at least {FormatCredits(projected)} credits.";
        }
    }

    private async Task SendAsync()
    {
        if (IsCloudMode() && _historyAuthorityDenied) return;
        if (HasUnresolvedExchange)
        {
            NotifyExchangeRecovery("Check the saved request before sending another message in this conversation.");
            return;
        }

        if (string.IsNullOrWhiteSpace(Prompt))
        {
            return;
        }

        var owner = CaptureRequestOwner();
        var requestCts = BeginActiveRequest();
        ShowInteractionNotice(string.Empty);
        var cancellationToken = requestCts.Token;
        var content = Prompt.Trim();
        var requestContext = SelectedContext;
        var visibleHistory = VisibleMessages();
        var clientMessageId = Guid.NewGuid().ToString("N");
        var contextPrepared = false;
        var preparationFailed = false;
        IsBusy = true;
        IsAssistantThinking = true;
        ResetQuoteForNextPrompt();
        SetPromptWithoutQuoteInvalidation(string.Empty);
        var outgoingMessage = new AiChatMessageItem(UserRole, content);
        Messages.Add(outgoingMessage);
        AddPendingAssistantMessage();
        RequestScrollToBottom(disableAnimation: false);
        await Task.Yield();

        try
        {
            VerifyRequestOwner(owner);
            await _apiClient.EnsureAiRegionAvailableAsync(cancellationToken);
            VerifyRequestOwner(owner);
            var outgoingMessages = (await ReadQuoteHistoryAsync(visibleHistory, cancellationToken, owner))
                .Concat([new AiChatMessage(UserRole, content)]).ToList();
            VerifyRequestOwner(owner);
            AssistantActivityText = PresentationMode == AiBillingPresentationMode.Metered
                ? "Preparing workspace context..."
                : "Thinking through the board...";
            var contextMessages = await BuildContextMessagesAsync(cancellationToken, owner, requestContext);
            VerifyRequestOwner(owner);
            contextPrepared = true;
            var requestMessages = contextMessages
                .Select(message => new AiChatMessage(message.Role, message.Content))
                .Concat(outgoingMessages)
                .ToList();
            var signature = BuildSignature(requestMessages);

            if (IsCloudMode() && PresentationMode == AiBillingPresentationMode.Metered)
            {
                var quote = await EnsureQuoteForSendAsync(requestMessages, signature, cancellationToken, owner);
                CommitRequest(owner, () => PendingReservedCredits = quote?.EstimatedQuantity ?? 0);
            }

            AssistantActivityText = "Thinking through the board...";
            var conversation = await EnsureSelectedConversationAsync(content, requestContext.BoardId, cancellationToken, owner);
            VerifyRequestOwner(owner);
            if (await TrySendIncrementalAsync(conversation, content, clientMessageId, requestContext.BoardId, contextMessages, cancellationToken, owner))
                return;

            var response = await _conversationStore.SendMessageAsync(
                conversation.Id,
                content,
                clientMessageId,
                requestContext.BoardId,
                contextMessages,
                cancellationToken, owner.Cloud ? owner.Account : null, mode: owner.Cloud ? WorkspaceDataMode.Cloud : WorkspaceDataMode.Local);
            VerifyRequestOwner(owner);
            await CompleteConversationResponseAsync(response, cancellationToken, owner);
        }
        catch (Exception) when (!IsRequestOwnerCurrent(owner))
        {
            // Do not send or publish an old account's quote/response into its replacement.
        }
        catch (Exception ex) when (ex is not AiRegionUnavailableException
            && !contextPrepared && !cancellationToken.IsCancellationRequested)
        {
            preparationFailed = true;
            CommitRequest(owner, () =>
            {
                RemovePendingAssistantMessage();
                Messages.Remove(outgoingMessage);
                if (string.IsNullOrWhiteSpace(Prompt)) SetPromptWithoutQuoteInvalidation(content);
                Status = FormatFriendlyError(ex);
                ShowInteractionNotice(Status);
            });
        }
        catch (AiRegionUnavailableException ex)
        {
            preparationFailed = true;
            CommitRequest(owner, () =>
            {
                RemovePendingAssistantMessage();
                Messages.Remove(outgoingMessage);
                if (string.IsNullOrWhiteSpace(Prompt)) SetPromptWithoutQuoteInvalidation(content);
                Status = RegionalMessage(ex.Code);
                ShowInteractionNotice(Status);
            });
            await RefreshRegionalAvailabilityAsync();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (IsActiveRequest(requestCts))
            {
                Status = HasUnresolvedExchange ? UnconfirmedExchangeMessage : "Kora request canceled.";
                CompletePendingAssistantError(Status);
            }
        }
        catch (Exception ex) when (IsTimeoutLike(ex))
        {
            Status = HasUnresolvedExchange ? UnconfirmedExchangeMessage : TimeoutMessage;
            CompletePendingAssistantError(Status);
        }
        catch (Exception ex)
        {
            var message = HasUnresolvedExchange ? UnconfirmedExchangeMessage : FormatFriendlyError(ex);
            Status = message;
            CompletePendingAssistantError(message);
        }
        finally
        {
            var isActiveRequest = IsActiveRequest(requestCts);
            if (isActiveRequest)
            {
                _activeRequestCts = null;
                RemovePendingAssistantMessage();
                PreserveCreditDisplayUntilRefresh(owner);
                PendingReservedCredits = 0;
                IsAssistantThinking = false;
                IsBusy = false;
                if (!preparationFailed && IsCloudMode() && IsRequestOwnerCurrent(owner) && !cancellationToken.IsCancellationRequested)
                {
                    await RefreshBillingCoreAsync(background: true);
                }
            }

            requestCts.Dispose();
        }
    }

    private async Task EstimateAsync()
    {
        if (string.IsNullOrWhiteSpace(Prompt))
        {
            return;
        }

        if (!IsCloudMode())
        {
            QuoteStatus = "Local AI does not use credit estimates.";
            return;
        }

        if (PresentationMode != AiBillingPresentationMode.Metered)
        {
            QuoteStatus = "Credit estimates are only shown when cloud AI credits are enforced.";
            return;
        }

        var owner = CaptureRequestOwner();
        var requestCts = BeginActiveRequest();
        var cancellationToken = requestCts.Token;
        var requestContext = SelectedContext;

        try
        {
            IsBusy = true;
            VerifyRequestOwner(owner);
            AssistantActivityText = "Estimating credits...";
            var visibleMessages = (await ReadQuoteHistoryAsync(VisibleMessages(), cancellationToken, owner))
                .Concat([new AiChatMessage(UserRole, Prompt.Trim())]).ToList();
            var requestMessages = await BuildRequestMessagesAsync(visibleMessages, cancellationToken, owner, requestContext);
            VerifyRequestOwner(owner);
            var quote = await QuoteAiChatAsync(requestMessages, cancellationToken, owner);
            CommitRequest(owner, () =>
            {
                _currentQuote = quote;
                _quoteOwner = owner;
                _quoteSignature = BuildSignature(requestMessages);
                HasQuote = true;
                IsQuoteStale = false;
                QuoteStatus = quote.Allowed ? "Estimate is ready." : $"Need {FormatCredits(quote.InsufficientQuantity)} more credits.";
                OnPropertyChanged(nameof(QuoteTitle));
                OnPropertyChanged(nameof(QuoteBreakdown));
            });
        }
        catch (Exception) when (!IsRequestOwnerCurrent(owner))
        {
            // A replacement account owns the current presentation.
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (IsActiveRequest(requestCts))
            {
                QuoteStatus = "Estimate canceled.";
            }
        }
        catch (Exception ex) when (IsTimeoutLike(ex))
        {
            QuoteStatus = TimeoutMessage;
        }
        catch (Exception ex)
        {
            QuoteStatus = FormatFriendlyError(ex);
        }
        finally
        {
            if (IsActiveRequest(requestCts))
            {
                _activeRequestCts = null;
                IsBusy = false;
            }

            requestCts.Dispose();
        }
    }

    private bool _isBillingRefreshing;

    private Task RefreshBillingAsync() => RefreshBillingCoreAsync(background: false);

    private async Task RefreshBillingCoreAsync(bool background)
    {
        if (IsBillingBusy || _isBillingRefreshing) return;
        if (!IsCloudMode())
        {
            _creditTransition = null;
            IsCheckingCloudAccess = false;
            ShowRemoteBilling = false;
            PresentationMode = AiBillingPresentationMode.Local;
            ShowCreditPacks = false;
            _usage = null;
            _aiCredits = null;
            RefreshCreditDisplay();
            RefreshStatus();
            return;
        }

        var generation = _backendSessionService.AuthenticationGeneration;
        var accountId = _backendSessionService.GetRememberedUser()?.Id;
        bool IsCurrent() => generation == _backendSessionService.AuthenticationGeneration
            && accountId == _backendSessionService.GetRememberedUser()?.Id;
        try
        {
            _isBillingRefreshing = true;
            if (!background)
            {
                IsBillingBusy = true;
                IsCheckingCloudAccess = true;
            }
            var snapshot = await _billingService.RefreshCloudAsync(background || CurrentCreditTransition is not null,
                account: new(accountId, generation));
            if (!IsCurrent()) return;
            ShowRemoteBilling = _backendSessionService.UsesServerSignIn
                ? snapshot.State is ClientBillingState.Active or ClientBillingState.PastDue or ClientBillingState.Required
                : snapshot.State is not ClientBillingState.LocalOpen and not ClientBillingState.CloudOpen;
            if (!ShowRemoteBilling) _pendingCheckoutReturnStatus = null;
            PresentationMode = ToPresentationMode(snapshot);
            _usage = snapshot.Usage;
            _aiCredits = snapshot.AiCredits;
            if (_backendSessionService.UsesServerSignIn)
            {
                if (CreditPacks.Count > 0) CreditPacks.Clear();
            }
            else if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(CreditPacks),
                         JsonSerializer.SerializeToElement(snapshot.CreditPacks)))
                ReplaceCollection(CreditPacks, snapshot.CreditPacks);
            ShowCreditPacks = PresentationMode == AiBillingPresentationMode.Metered && CreditPacks.Count > 0;
            Status = _pendingCheckoutReturnStatus ?? FormatSnapshotStatus(snapshot, PresentationMode);
            if (_billingNoticeRevision == _interactionNoticeRevision) ShowInteractionNotice(string.Empty);
            _billingNoticeRevision = null;
            if (!string.IsNullOrWhiteSpace(_pendingCheckoutReturnStatus)) ShowInteractionNotice(_pendingCheckoutReturnStatus);
            _pendingCheckoutReturnStatus = null;
            _creditTransition = null;
            RefreshCreditDisplay();
        }
        catch (ClientBillingAccountChangedException) { }
        catch (Exception ex)
        {
            if (IsCurrent())
            {
                if (_backendSessionService.UsesServerSignIn)
                {
                    ShowRemoteBilling = false;
                    PresentationMode = AiBillingPresentationMode.Unavailable;
                    ShowCreditPacks = false;
                    _usage = null;
                    _aiCredits = null;
                    _pendingCheckoutReturnStatus = null;
                    RefreshCreditDisplay();
                    Status = "Could not verify Kora access. Check your connection and retry.";
                }
                else Status = FormatFriendlyError(ex);
                ShowInteractionNotice(Status);
                _billingNoticeRevision = _interactionNoticeRevision;
            }
        }
        finally
        {
            _isBillingRefreshing = false;
            if (!background)
            {
                IsCheckingCloudAccess = false;
                IsBillingBusy = false;
            }
        }
    }

    private async Task LoadContextOptionsAsync()
    {
        if (UsesPagedContextChoices)
        {
            await ResetContextPagesAsync();
            return;
        }
        try
        {
            var previousBoardId = SelectedContext.BoardId;
            var contexts = await _workspaceContextProvider.GetAvailableContextsAsync();
            ReplaceCollection(ContextOptions, contexts.Count > 0
                ? contexts
                : [ClientAiWorkspaceContextOption.AllBoards]);

            SelectedContext = ContextOptions.FirstOrDefault(option => option.BoardId == previousBoardId)
                ?? ContextOptions.FirstOrDefault(option => option.IsAllBoards)
                ?? ClientAiWorkspaceContextOption.AllBoards;
            NotifySelectedContextChanged();
        }
        catch
        {
            if (ContextOptions.Count == 0)
            {
                ContextOptions.Add(ClientAiWorkspaceContextOption.AllBoards);
            }

            SelectedContext = ContextOptions.FirstOrDefault(option => option.IsAllBoards)
                ?? ClientAiWorkspaceContextOption.AllBoards;
            NotifySelectedContextChanged();
        }
    }

    private async Task StartCreditCheckoutAsync(BillingPlanOption? plan)
    {
        // Keep one owner of the shared busy flag, including direct command calls.
        // The owner always releases it, even after authentication changes.
        if (IsBillingBusy || _backendSessionService.UsesServerSignIn) return;
        if (plan is null)
        {
            return;
        }

        if (!ShowCreditPacks)
        {
            ShowInteractionNotice(Status = "Kora AI is included with the Personal plan. Upgrade before buying AI credit packs.");
            return;
        }

        var generation = _backendSessionService.AuthenticationGeneration;
        var account = new ClientBillingAccountContext(_backendSessionService.GetRememberedUser()?.Id, generation);
        bool IsCurrent() => _backendSessionService.AuthenticationGeneration == generation
            && _backendSessionService.GetRememberedUser()?.Id == account.AccountId;
        try
        {
            IsBillingBusy = true;
            var message = await _billingService.StartCheckoutAsync(
                plan,
                BillingCheckoutReturnTarget.AiAssistant,
                account: account);
            if (IsCurrent()) ShowInteractionNotice(Status = message);
        }
        catch (ClientBillingAccountChangedException)
        {
            // The initiating account is gone; preserve the current account's feedback.
        }
        catch (Exception ex)
        {
            if (IsCurrent()) ShowInteractionNotice(Status = FormatFriendlyError(ex));
        }
        finally
        {
            IsBillingBusy = false;
        }
    }

    private async Task<BillingUsageQuoteResponseDto?> EnsureQuoteForSendAsync(
        IReadOnlyList<AiChatMessage> outgoingMessages,
        string signature,
        CancellationToken cancellationToken, KoraRequestOwner owner)
    {
        VerifyRequestOwner(owner);
        if (_quoteOwner == owner && _currentQuote is not null && _quoteSignature == signature && _currentQuote.Allowed)
        {
            return _currentQuote;
        }

        QuoteStatus = "Estimating credits...";
        AssistantActivityText = "Estimating credits...";
        var quote = await QuoteAiChatAsync(outgoingMessages, cancellationToken, owner);
        CommitRequest(owner, () =>
        {
            _currentQuote = quote;
            _quoteOwner = owner;
            _quoteSignature = signature;
            HasQuote = true;
            IsQuoteStale = false;
            OnPropertyChanged(nameof(QuoteTitle));
            OnPropertyChanged(nameof(QuoteBreakdown));
        });
        if (!quote.Allowed)
        {
            throw new InvalidOperationException($"You're short {FormatCredits(quote.InsufficientQuantity)} AI credits for this request.");
        }

        QuoteStatus = "Estimate is ready.";
        return quote;
    }

    private async Task NewChatAsync()
    {
        var owner = CaptureRequestOwner();
        ShowInteractionNotice(string.Empty);
        IsConversationLoading = true;
        try
        {
            VerifyRequestOwner(owner);
            var conversation = await _conversationStore.CreateAsync(SelectedContext.BoardId, "New chat", account: owner.Cloud ? owner.Account : null, mode: owner.Cloud ? WorkspaceDataMode.Cloud : WorkspaceDataMode.Local);
            CommitRequest(owner, () =>
            {
                UpsertConversation(conversation, owner);
                ClearHistoryPages();
                SelectedConversation = conversation;
                Messages.Clear();
                ClearPendingActions();
                ResetQuoteForNextPrompt("New chat started. Shorter conversations usually cost fewer credits.");
                NotifyConversationListChanged();
            });
            if (owner.Cloud) await RefreshConversationsAsync();
        }
        catch (Exception ex)
        {
            if (IsRequestOwnerCurrent(owner)) ShowInteractionNotice(Status = FormatFriendlyError(ex));
        }
        finally
        {
            IsConversationLoading = false;
        }
    }

    private async Task LoadConversationsAsync()
    {
        var owner = CaptureRequestOwner();
        if (IsConversationPageOwner(owner))
        {
            await RefreshConversationsAsync();
            return;
        }
        var workspaceId = _workspaceSelectionService.CurrentWorkspaceId;
        _conversationPageOwner = owner;
        _conversationPageWorkspaceId = workspaceId;
        _conversationWindowGeneration++;
        _retainedConversationCount = string.Empty;
        _conversationVisibleId = null;
        _conversationVisibleIds.Clear();
        var authorityGeneration = _historyAuthorityGeneration;
        _conversationAuthorityGeneration = authorityGeneration;
        _conversationOwners.Clear();
        ConversationPages.Reset(async (read, cancellationToken) =>
        {
            VerifyRequestOwner(owner);
            var account = owner.Cloud ? owner.Account : null;
            var mode = owner.Cloud ? WorkspaceDataMode.Cloud : WorkspaceDataMode.Local;
            PageDto<AiConversationSummaryDto> result;
            if (_conversationStore is IClientPagedAiConversationStore paged)
                result = await paged.ListPageAsync(new PageRequest { PageSize = 50, Cursor = read.Cursor }, cancellationToken,
                    account, mode, read.AnchorId, read.BeforeId);
            else
            {
                if (owner.Cloud) throw new InvalidOperationException("Cloud Kora requires canonical conversation windows.");
                // Local/test stores retain their existing complete-history behavior.
                var items = await _conversationStore.ListAsync(cancellationToken, account, mode);
                result = new(items, null, "local", items.Count);
            }

            VerifyRequestOwner(owner);
            cancellationToken.ThrowIfCancellationRequested();
            // The remote store may initialize selection on the first read. It already
            // fences that selected workspace around HTTP before returning this page.
            if (workspaceId is null && _conversationPageOwner == owner)
            {
                workspaceId = _workspaceSelectionService.CurrentWorkspaceId;
                _conversationPageWorkspaceId = workspaceId;
            }
            return result;
        }, () => IsRequestOwnerCurrent(owner) && _workspaceSelectionService.CurrentWorkspaceId == workspaceId
            && authorityGeneration == _historyAuthorityGeneration, CaptureConversationBookmark,
            token => ConfirmConversationAuthorityAsync(owner, token), completeLocal: !owner.Cloud);
        await LoadMoreConversationsAsync();
    }

    private async Task LoadMoreConversationsAsync()
    {
        var owner = CaptureRequestOwner();
        if (!IsConversationPageOwner(owner)) { await LoadConversationsAsync(); return; }
        await ConversationPages.LoadMoreAsync();
        RegisterConversationPageOwner(owner);
    }

    private async Task RefreshConversationsAsync()
    {
        var owner = CaptureRequestOwner();
        if (!IsConversationPageOwner(owner)) { await LoadConversationsAsync(); return; }
        await ConversationPages.RefreshAsync();
        RegisterConversationPageOwner(owner);
    }

    private async Task LoadPreviousConversationsAsync()
    {
        var owner = CaptureRequestOwner();
        if (!IsConversationPageOwner(owner)) return;
        await ConversationPages.LoadPreviousAsync();
        RegisterConversationPageOwner(owner);
    }

    private void RegisterConversationPageOwner(KoraRequestOwner owner)
    {
        if (!IsRequestOwnerCurrent(owner) || !IsConversationPageOwner(owner)) return;
        if (ConversationPages.CollectionVersion is not null && !ConversationPages.HasError) _historyAuthorityDenied = false;
        RefreshInputCommands();
        CommitRequest(owner, () =>
        {
            foreach (var conversation in Conversations) _conversationOwners[conversation] = owner;
            foreach (var removed in _conversationOwners.Keys.Where(item => !Conversations.Contains(item)
                         && !ReferenceEquals(item, SelectedConversation)).ToArray())
                _conversationOwners.Remove(removed);
            NotifyConversationListChanged();
        });
    }

    private bool IsConversationPageOwner(KoraRequestOwner owner) =>
        owner == _conversationPageOwner && _workspaceSelectionService.CurrentWorkspaceId == _conversationPageWorkspaceId
        && _conversationAuthorityGeneration == _historyAuthorityGeneration;

    private async Task SelectConversationAsync(AiConversationSummaryDto? conversation)
    {
        if (conversation is null)
        {
            return;
        }

        if (!_conversationOwners.TryGetValue(conversation, out var owner)) return;
        ShowInteractionNotice(string.Empty);
        IsConversationLoading = true;
        try
        {
            VerifyRequestOwner(owner);
            if (owner.Cloud && _conversationStore is IClientAiHistoryReader history)
            {
                await SelectPagedConversationAsync(conversation.Id, history, owner);
                return;
            }
            if (owner.Cloud) throw new InvalidOperationException("Cloud Kora requires canonical message windows.");
            var detail = await _conversationStore.GetAsync(conversation.Id, account: owner.Cloud ? owner.Account : null, mode: owner.Cloud ? WorkspaceDataMode.Cloud : WorkspaceDataMode.Local);
            CommitRequest(owner, () =>
            {
                _conversationOwners[detail] = owner;
                SelectedConversation = detail;
                SetMessagesFromConversation(detail);
                RequestScrollToBottom(disableAnimation: true);
                ResetQuoteForNextPrompt();
                Status = "Conversation loaded.";
            });
        }
        catch (Exception ex)
        {
            if (IsRequestOwnerCurrent(owner)) ShowInteractionNotice(Status = FormatFriendlyError(ex));
        }
        finally
        {
            IsConversationLoading = false;
        }
    }

    private async Task DeleteConversationAsync(AiConversationSummaryDto? conversation)
    {
        if (conversation is null)
        {
            return;
        }

        if (!_conversationOwners.TryGetValue(conversation, out var owner)) return;
        IsConversationLoading = true;
        try
        {
            VerifyRequestOwner(owner);
            await _conversationStore.DeleteAsync(conversation.Id, account: owner.Cloud ? owner.Account : null, mode: owner.Cloud ? WorkspaceDataMode.Cloud : WorkspaceDataMode.Local);
            CommitRequest(owner, () =>
            {
                ConversationPages.AcknowledgeDeletion(conversation.Id);
                _conversationOwners.Remove(conversation);
                if (SelectedConversationId == conversation.Id)
                {
                    ClearHistoryPages();
                    SelectedConversation = null;
                    Messages.Clear();
                    ClearPendingActions();
                }

                NotifyConversationListChanged();
                Status = "Conversation deleted.";
            });
        }
        catch (Exception ex)
        {
            if (IsRequestOwnerCurrent(owner)) ShowInteractionNotice(Status = FormatFriendlyError(ex));
        }
        finally
        {
            IsConversationLoading = false;
        }
    }

    public ClientBillingAccountContext CaptureCloudHistoryAccount() => CaptureRequestOwner().Account;

    private async Task DeleteCloudHistoryAsync(ClientBillingAccountContext? account)
    {
        var owner = CaptureRequestOwner() with { Cloud = true, Account = account ?? CaptureCloudHistoryAccount() };
        IsConversationLoading = true;
        try
        {
            VerifyRequestOwner(owner);
            await _conversationStore.DeleteCloudHistoryAsync(account: owner.Account, mode: WorkspaceDataMode.Cloud);
            CommitRequest(owner, () =>
            {
                ConversationPages.CancelPendingRead();
                Conversations.Clear();
                _conversationOwners.Clear();
                ClearHistoryPages();
                SelectedConversation = null;
                Messages.Clear();
                ClearPendingActions();
                NotifyConversationListChanged();
                Status = "Stored cloud Kora conversation history was deleted.";
            });
        }
        catch (Exception ex)
        {
            if (IsRequestOwnerCurrent(owner)) ShowInteractionNotice(Status = $"Could not delete Kora history. {FormatFriendlyError(ex)}");
        }
        finally
        {
            IsConversationLoading = false;
        }
    }

    private async Task<AiConversationSummaryDto> EnsureSelectedConversationAsync(
        string firstPrompt,
        int? boardId,
        CancellationToken cancellationToken, KoraRequestOwner owner)
    {
        VerifyRequestOwner(owner);
        if (SelectedConversation is not null)
        {
            if (!_conversationOwners.TryGetValue(SelectedConversation, out var selectedOwner) || selectedOwner != owner)
                throw new OperationCanceledException("This conversation belongs to an earlier session. Start a new chat.");
            return SelectedConversation;
        }

        var conversation = await _conversationStore.CreateAsync(
            boardId,
            CreateConversationTitle(firstPrompt),
            cancellationToken, owner.Cloud ? owner.Account : null, mode: owner.Cloud ? WorkspaceDataMode.Cloud : WorkspaceDataMode.Local);
        CommitRequest(owner, () =>
        {
            UpsertConversation(conversation, owner);
            SelectedConversation = conversation;
            NotifyConversationListChanged();
        });
        return conversation;
    }

    private void UpsertConversation(AiConversationSummaryDto conversation, KoraRequestOwner owner)
    {
        VerifyRequestOwner(owner);
        if (owner.Cloud)
        {
            _retainedConversationCount = ConversationWindowStatus;
            ConversationPages.InvalidateAfterWrite();
        }
        else ConversationPages.CancelPendingRead();
        _conversationOwners[conversation] = owner;
        if (owner.Cloud) return;
        var existing = Conversations.FirstOrDefault(item => item.Id == conversation.Id);
        if (existing is not null)
        {
            var index = Conversations.IndexOf(existing);
            Conversations[index] = conversation;
        }
        else
        {
            Conversations.Insert(0, conversation);
        }

        NotifyConversationListChanged();
    }

    private void NotifyConversationListChanged()
    {
        OnPropertyChanged(nameof(HasConversations));
        OnPropertyChanged(nameof(HasNoConversations));
        OnPropertyChanged(nameof(IsInitialConversationLoading));
        OnPropertyChanged(nameof(IsConversationPageLoading));
    }

    private void SetMessagesFromConversation(AiConversationDetailDto conversation)
    {
        ReconcileConversationMessages(conversation, removeMissing: true);
        ClearPendingActions();
    }

    private void NewChat()
    {
        ClearHistoryPages();
        Messages.Clear();
        ClearPendingActions();
        SelectedConversation = null;
        ResetQuoteForNextPrompt("New chat started. Shorter conversations usually cost fewer credits.");
    }

    private void OpenSettings() => _navigationService.NavigateTo(NavigationPageKeys.SettingsPage);

    public async Task OpenReadResultTaskAsync(KanbanTasker.Presentation.Models.BoardNavigationRequest target)
    {
        if (target.WorkspaceId is not > 0 || target.TaskId is not > 0 ||
            !IsCloudMode() || target.WorkspaceId != _workspaceSelectionService.CurrentWorkspaceId)
        {
            ShowInteractionNotice(Status = "Open this conversation's cloud workspace before opening its task.");
            return;
        }
        var workspaceId = target.WorkspaceId!.Value;
        var conversationId = SelectedConversationId;
        var owner = CaptureRequestOwner();
        var generation = ++_taskNavigationGeneration;
        bool Current() => !_contextReadsClosed && generation == _taskNavigationGeneration &&
            conversationId == SelectedConversationId && IsRequestOwnerCurrent(owner);
        try
        {
            VerifyRequestOwner(owner);
            var token = _navigationTokens is null ? null : await _navigationTokens.GetAccessTokenAsync();
            if (!Current()) return;
            if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("Sign in before opening this cloud task.");
            var boardId = await ReadResultBoardIdAsync(workspaceId, target.TaskId!.Value, token, owner);
            if (!Current()) return;
            if (boardId is null)
            {
                ShowInteractionNotice(Status = "That task is no longer available.");
                return;
            }
            CommitRequest(owner, () => _navigationService.NavigateTo(NavigationPageKeys.BoardsPage, target with { BoardId = boardId.Value }));
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (Current()) CommitRequest(owner, () => ShowInteractionNotice(Status = FormatFriendlyError(exception)));
        }
    }

    private async Task ApplyPendingActionAsync(AiPendingActionItem? action)
    {
        if (action is null || !action.CanApply)
        {
            return;
        }

        if (!_actionOwners.TryGetValue(action, out var context)) return;
        var owner = context.Owner;
        if (!IsRequestOwnerCurrent(owner)) return;
        action.IsBusy = true;
        action.Status = "Applying...";
        ApplyPendingActionCommand.NotifyCanExecuteChanged();

        try
        {
            VerifyRequestOwner(owner);
            AiConversationActionResultDto result;
            if (action.ConversationActionId is { } conversationActionId && context.ConversationId is { } conversationId)
            {
                var execution = await _conversationStore.ExecuteActionAsync(conversationId, conversationActionId, account: owner.Cloud ? owner.Account : null, mode: owner.Cloud ? WorkspaceDataMode.Cloud : WorkspaceDataMode.Local);
                CommitRequest(owner, () => action.ApplyExecutionState(execution.Action));
                result = execution.Result;
            }
            else
            {
                if (owner.Cloud) throw new InvalidOperationException("Reload the cloud conversation before applying this action.");
                var toolResult = await _localAiToolExecutor.ExecuteAsync(new AiToolCall(action.Name, action.Arguments));
                result = new AiConversationActionResultDto
                {
                    Name = toolResult.Name,
                    Success = toolResult.Success,
                    Content = toolResult.Content
                };
            }

            CommitRequest(owner, () =>
            {
                action.IsApplied = result.Success;
                action.Status = result.Success ? result.Content : result.Content;
                Status = result.Success ? "Kora action applied." : "Kora action needs attention.";
                if (result.Success && IsTaskActivityAction(action.Name))
                {
                    _taskActivityRefreshNotifier.NotifyTaskActivityChanged(GetActionTaskId(action));
                }

                if (result.Success)
                {
                    PendingActions.Remove(action);
                    OnPropertyChanged(nameof(HasPendingActions));
                }
            });
        }
        catch (Exception ex)
        {
            if (IsRequestOwnerCurrent(owner))
            {
                action.Status = FormatFriendlyError(ex);
                Status = "Kora action could not be applied.";
            }
        }
        finally
        {
            action.IsBusy = false;
            ApplyPendingActionCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task CompleteConversationResponseAsync(
        SendAiConversationMessageResponseDto response,
        CancellationToken cancellationToken, KoraRequestOwner owner)
    {
        VerifyRequestOwner(owner);
        UpsertConversation(response.Conversation, owner);
        SelectedConversation = response.Conversation;

        var autoActions = response.AssistantMessage.Actions
            .Where(action => string.Equals(action.Status, "pending", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (autoActions.Count == 0)
        {
            ReconcileActiveConversationMessages(response.Conversation);
            RequestScrollToBottom(disableAnimation: false);
            Status = "Assistant replied.";
            return;
        }

        var resultLines = new List<string>();
        foreach (var action in autoActions)
        {
            VerifyRequestOwner(owner);
            var result = await _conversationStore.ExecuteActionAsync(response.Conversation.Id, action.Id, cancellationToken, owner.Cloud ? owner.Account : null, mode: owner.Cloud ? WorkspaceDataMode.Cloud : WorkspaceDataMode.Local);
            VerifyRequestOwner(owner);
            resultLines.Add(result.Result.Success
                ? result.Result.Content
                : $"Could not complete Kora action: {result.Result.Content}");
            if (result.Result.Success)
            {
                var taskId = GetActionTaskId(action);
                if (taskId > 0)
                {
                    NotifyTaskChanged(action.Name, taskId);
                }
            }
        }

        VerifyRequestOwner(owner);
        var refreshed = await _conversationStore.GetAsync(response.Conversation.Id, cancellationToken, owner.Cloud ? owner.Account : null, mode: owner.Cloud ? WorkspaceDataMode.Cloud : WorkspaceDataMode.Local);
        VerifyRequestOwner(owner);
        ReconcileActiveConversationMessages(refreshed);
        RequestScrollToBottom(disableAnimation: false);
        SelectedConversation = refreshed;
        UpsertConversation(refreshed, owner);
        Status = resultLines.All(line => !line.StartsWith("Could not", StringComparison.OrdinalIgnoreCase))
            ? autoActions.All(action => action.Name is "search_tasks" or "list_boards")
                ? "Search complete."
                : "Kora updated your board."
            : "Kora action needs attention.";
    }

    private async Task<bool> CompleteAssistantResponseAsync(AiChatResponse response)
    {
        var autoActions = response.PendingActions.ToList();
        CompletePendingAssistantMessage(FormatAssistantMessage(response.AssistantMessage, [], autoActions));
        ClearPendingActions();

        if (autoActions.Count == 0)
        {
            return false;
        }

        var results = new List<AiToolResult>();
        foreach (var action in autoActions)
        {
            results.Add(await ExecuteAiActionAsync(action));
        }

        var successfulActions = autoActions.Zip(results)
            .Where(pair => pair.Second.Success)
            .Where(pair => GetActionTaskId(pair.First) > 0)
            .ToList();

        foreach (var pair in successfulActions)
        {
            NotifyTaskChanged(pair.First.Name, GetActionTaskId(pair.First));
        }

        var resultText = string.Join(
            Environment.NewLine,
            results.Select(result => result.Success
                ? result.Content
                : $"Could not complete Kora action: {result.Content}"));
        ReplaceLastAssistantMessage(string.IsNullOrWhiteSpace(resultText)
            ? "Kora updated your board."
            : resultText);
        Status = results.All(result => result.Success)
            ? autoActions.All(action => action.Name is "search_tasks" or "list_boards")
                ? "Search complete."
                : "Kora updated your board."
            : "Kora action needs attention.";
        return true;
    }

    private void NotifyTaskChanged(string actionName, int taskId)
    {
        if (taskId <= 0)
        {
            return;
        }

        // Activity updates need the focused task pane to refresh. Other task mutations are
        // persisted through the same services and are reflected the next time board data reloads.
        if (IsTaskActivityAction(actionName))
        {
            _taskActivityRefreshNotifier.NotifyTaskActivityChanged(taskId);
        }
    }

    private async Task<AiToolResult> ExecuteAiActionAsync(AiPendingAction action)
    {
        var call = new AiToolCall(action.Name, action.Arguments);
        return IsCloudMode()
            ? _workspaceSelectionService.CurrentWorkspaceId is int workspaceId
                ? await _apiClient.ExecuteAiActionAsync(workspaceId, call)
                : await _apiClient.ExecuteAiActionAsync(call)
            : await _localAiToolExecutor.ExecuteAsync(call);
    }

    public bool ShowQuoteStatus =>
        !string.IsNullOrWhiteSpace(QuoteStatus)
        && (HasQuote
            || IsQuoteStale
            || (!string.Equals(QuoteStatus, InitialQuoteStatus, StringComparison.Ordinal)
                && !string.Equals(QuoteStatus, DefaultQuoteStatus, StringComparison.Ordinal)));

    private void SetPendingActions(IReadOnlyList<AiPendingAction> actions)
    {
        var owner = CaptureRequestOwner();
        _actionOwners.Clear();
        PendingActions.Clear();
        foreach (var action in actions)
        {
            var item = new AiPendingActionItem(action);
            _actionOwners[item] = (owner, SelectedConversationId);
            PendingActions.Add(item);
        }

        OnPropertyChanged(nameof(HasPendingActions));
        ApplyPendingActionCommand.NotifyCanExecuteChanged();
    }

    private void SetPendingActions(IReadOnlyList<AiConversationActionDto> actions)
    {
        var owner = CaptureRequestOwner();
        _actionOwners.Clear();
        PendingActions.Clear();
        foreach (var action in actions)
        {
            var item = new AiPendingActionItem(action);
            _actionOwners[item] = (owner, SelectedConversationId);
            PendingActions.Add(item);
        }

        OnPropertyChanged(nameof(HasPendingActions));
        ApplyPendingActionCommand.NotifyCanExecuteChanged();
    }

    private void ClearPendingActions()
    {
        _actionOwners.Clear();
        PendingActions.Clear();
        OnPropertyChanged(nameof(HasPendingActions));
        ApplyPendingActionCommand.NotifyCanExecuteChanged();
    }

    private void RefreshStatus()
    {
        Status = PresentationMode switch
        {
            AiBillingPresentationMode.Locked when IsCloudMode() => LockedAiMessage,
            AiBillingPresentationMode.Unavailable when IsCloudMode() && _backendSessionService.UsesServerSignIn =>
                "Kora is unavailable on your server.",
            AiBillingPresentationMode.Unavailable when IsCloudMode() =>
                "Hosted AI is unavailable right now. Open Account & plan to refresh cloud access.",
            _ => IsCloudMode()
                ? "Using backend AI through the Kanban Tasker API."
                : _localOpenAiCredentialService.HasApiKey()
                    ? "Ask across your local workspace."
                    : "Add your OpenAI key in Settings to use local AI."
        };
        OnPropertyChanged(nameof(HasLocalAiKey));
        OnPropertyChanged(nameof(ShowLocalAssistantCard));
        OnPropertyChanged(nameof(LocalAssistantStatusText));
    }

    private void MarkQuoteStale()
    {
        if (HasQuote && !string.IsNullOrWhiteSpace(Prompt))
        {
            IsQuoteStale = true;
            QuoteStatus = "Estimate needs refresh.";
        }
    }

    private bool IsCloudMode() =>
        _billingService.IsCloudMode;

    public void CancelActiveRequest()
    {
        var requestCts = _activeRequestCts;
        if (requestCts is null)
        {
            return;
        }

        _activeRequestCts = null;
        requestCts.Cancel();
        RemovePendingAssistantMessage();
        PendingReservedCredits = 0;
        IsAssistantThinking = false;
        IsBusy = false;
        AssistantActivityText = "Thinking through the board...";
        RefreshInputCommands();
    }

    private CancellationTokenSource BeginActiveRequest()
    {
        var previous = _activeRequestCts;
        _activeRequestCts = new CancellationTokenSource();
        if (previous is not null)
        {
            previous.Cancel();
        }

        return _activeRequestCts;
    }

    private bool IsActiveRequest(CancellationTokenSource requestCts) =>
        ReferenceEquals(_activeRequestCts, requestCts);

    private async Task<IReadOnlyList<AiChatMessage>> BuildRequestMessagesAsync(
        IReadOnlyList<AiChatMessage> visibleMessages,
        CancellationToken cancellationToken, KoraRequestOwner owner, ClientAiWorkspaceContextOption requestContext)
    {
        try
        {
            await _workspaceSelectionService.InitializeAsync();
            VerifyRequestOwner(owner);
            var contextMessage = await _workspaceContextProvider.BuildContextMessageAsync(requestContext, cancellationToken);
            VerifyRequestOwner(owner);
            return [ToAiChatMessage(contextMessage), .. visibleMessages];
        }
        catch (AiWorkspaceContextScopeException) { throw; }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (!owner.Cloud)
        {
            VerifyRequestOwner(owner);
            Status = $"Workspace context could not be loaded. Sending without context. {FormatFriendlyError(ex)}";
            return visibleMessages;
        }
    }

    private async Task<IReadOnlyList<AiConversationContextMessageDto>> BuildContextMessagesAsync(
        CancellationToken cancellationToken, KoraRequestOwner owner, ClientAiWorkspaceContextOption requestContext)
    {
        try
        {
            await _workspaceSelectionService.InitializeAsync();
            VerifyRequestOwner(owner);
            var contextMessage = await _workspaceContextProvider.BuildContextMessageAsync(requestContext, cancellationToken);
            VerifyRequestOwner(owner);
            return
            [
                new AiConversationContextMessageDto
                {
                    Role = contextMessage.Role,
                    Content = contextMessage.Content
                }
            ];
        }
        catch (AiWorkspaceContextScopeException) { throw; }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (!owner.Cloud)
        {
            VerifyRequestOwner(owner);
            Status = $"Workspace context could not be loaded. Sending without context. {FormatFriendlyError(ex)}";
            ShowInteractionNotice(Status);
            return [];
        }
    }

    private AiChatRequest CreateAiRequest(IReadOnlyList<AiChatMessage> messages) => new(
        messages,
        _workspaceSelectionService.CurrentWorkspaceId?.ToString());

    private Task<BillingUsageQuoteResponseDto> QuoteAiChatAsync(
        IReadOnlyList<AiChatMessage> messages,
        CancellationToken cancellationToken, KoraRequestOwner owner) =>
        _billingService.QuoteAiChatAsync(
            ToClientAiChatMessages(messages),
            owner.WorkspaceId?.ToString(),
            cancellationToken: cancellationToken, account: owner.Account);

    private sealed record KoraRequestOwner(bool Cloud, ClientBillingAccountContext Account, int? WorkspaceId, long WorkspaceGeneration);
    private long _workspaceRequestGeneration;
    private KoraRequestOwner? _quoteOwner;

    private KoraRequestOwner CaptureRequestOwner()
    {
        var generation = _backendSessionService.AuthenticationGeneration;
        return new(IsCloudMode(), new(_backendSessionService.GetRememberedUser()?.Id, generation),
            _workspaceSelectionService.CurrentWorkspaceId, _workspaceRequestGeneration);
    }

    private void VerifyRequestOwner(KoraRequestOwner owner) => CommitRequest(owner, () => { });

    private void CommitRequest(KoraRequestOwner owner, Action action)
    {
        void Commit()
        {
            if (IsCloudMode() != owner.Cloud) throw new OperationCanceledException("The workspace mode changed.");
            if (_workspaceSelectionService.CurrentWorkspaceId != owner.WorkspaceId || _workspaceRequestGeneration != owner.WorkspaceGeneration)
                throw new OperationCanceledException("The Kora workspace changed.");
            action();
        }
        if (owner.Cloud)
        {
            if (owner.Account.AccountId is not int id) throw new OperationCanceledException("Sign in before using cloud Kora.");
            _backendSessionService.CommitAccountState(id, owner.Account.AuthenticationGeneration, Commit);
        }
        else Commit();
    }

    private bool IsRequestOwnerCurrent(KoraRequestOwner owner)
    {
        try { VerifyRequestOwner(owner); return true; }
        catch (OperationCanceledException) { return false; }
    }

    private static AiChatMessage ToAiChatMessage(ClientAiChatMessage message) =>
        new(message.Role, message.Content);

    private static IReadOnlyList<ClientAiChatMessage> ToClientAiChatMessages(IReadOnlyList<AiChatMessage> messages) =>
        messages.Where(message => !IsAssistantPending(message))
            .Select(message => new ClientAiChatMessage(message.Role, message.Content))
            .ToList();

    private static string BuildSignature(IReadOnlyList<AiChatMessage> messages) =>
        string.Join('\u001f', messages.Where(message => !IsAssistantPending(message)).Select(message => $"{message.Role}:{message.Content}"));

    private IReadOnlyList<AiChatMessage> VisibleMessages() =>
        Messages.Where(message => !IsAssistantPending(message))
            .Select(message => new AiChatMessage(message.Role, message.Content))
            .ToList();

    private void SetPromptWithoutQuoteInvalidation(string value)
    {
        _suppressQuoteStale = true;
        try
        {
            Prompt = value;
        }
        finally
        {
            _suppressQuoteStale = false;
        }
    }

    private void ResetQuoteForNextPrompt(string status = DefaultQuoteStatus)
    {
        _currentQuote = null;
        _quoteSignature = null;
        HasQuote = false;
        IsQuoteStale = false;
        QuoteStatus = status;
        OnPropertyChanged(nameof(QuoteTitle));
        OnPropertyChanged(nameof(QuoteBreakdown));
    }

    private void AddPendingAssistantMessage()
    {
        RemovePendingAssistantMessage();
        Messages.Add(new AiChatMessageItem(AssistantPendingRole, AssistantActivityText));
        RequestScrollToBottom(disableAnimation: false);
    }

    private void RequestScrollToBottom(bool disableAnimation) =>
        ScrollToBottomRequested?.Invoke(disableAnimation);

    private void ReconcileActiveConversationMessages(AiConversationDetailDto conversation)
    {
        ReconcileConversationMessages(conversation, removeMissing: false);
    }

    private void ReconcileConversationMessages(AiConversationDetailDto conversation, bool removeMissing)
        => ReconcileMessageResults(conversation.Messages, removeMissing);

    private void ReconcileMessageResults(IEnumerable<AiConversationMessageDto> messages, bool removeMissing)
    {
        RemovePendingAssistantMessage();

        var ordered = messages
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.Id)
            .ToList();
        var expectedIds = ordered.Where(item => item.Id > 0)
            .Select(item => item.Id)
            .ToHashSet();

        foreach (var message in ordered)
        {
            var existing = message.Id > 0
                ? Messages.FirstOrDefault(item => item.ConversationMessageId == message.Id)
                : null;

            if (existing is not null)
            {
                existing.Apply(message);
                continue;
            }

            var transient = Messages.FirstOrDefault(item =>
                item.ConversationMessageId is null &&
                !IsAssistantPending(item) &&
                string.Equals(item.Role, message.Role, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.Content, message.Content, StringComparison.Ordinal));

            if (transient is not null)
            {
                transient.Apply(message);
            }
            else
            {
                Messages.Add(new AiChatMessageItem(message));
            }
        }

        if (!removeMissing)
        {
            return;
        }

        for (var i = Messages.Count - 1; i >= 0; i--)
        {
            var item = Messages[i];
            if (item.ConversationMessageId is { } id)
            {
                if (!expectedIds.Contains(id))
                {
                    Messages.RemoveAt(i);
                }

                continue;
            }

            if (!ordered.Any(message =>
                    string.Equals(message.Role, item.Role, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(message.Content, item.Content, StringComparison.Ordinal)))
            {
                Messages.RemoveAt(i);
            }
        }
    }

    private void UpdatePendingAssistantMessage(string content)
    {
        foreach (var message in Messages)
        {
            if (IsAssistantPending(message))
            {
                message.Content = content;
            }
        }
    }

    private void CompletePendingAssistantMessage(string content)
    {
        var pending = Messages.FirstOrDefault(IsAssistantPending);
        if (pending is null)
        {
            Messages.Add(new AiChatMessageItem(AssistantRole, content));
            return;
        }

        pending.Content = content;
        pending.Role = AssistantRole;
    }

    private void CompletePendingAssistantError(string content)
    {
        if (Messages.Any(IsAssistantPending))
        {
            CompletePendingAssistantMessage(string.IsNullOrWhiteSpace(content)
                ? "Kora could not complete that request. Please try again."
                : content);
        }
    }

    private void RemovePendingAssistantMessage()
    {
        for (var i = Messages.Count - 1; i >= 0; i--)
        {
            if (IsAssistantPending(Messages[i]))
            {
                Messages.RemoveAt(i);
            }
        }
    }

    private static bool IsAssistantPending(AiChatMessage message) =>
        string.Equals(message.Role, AssistantPendingRole, StringComparison.OrdinalIgnoreCase);

    private static bool IsAssistantPending(AiChatMessageItem message) =>
        string.Equals(message.Role, AssistantPendingRole, StringComparison.OrdinalIgnoreCase);

    private static string FormatAssistantMessage(
        string? content,
        IReadOnlyList<AiPendingAction> pendingActions,
        IReadOnlyList<AiPendingAction>? autoActions = null)
    {
        if (!string.IsNullOrWhiteSpace(content))
        {
            return content;
        }

        return pendingActions.Count > 0
            ? "Kora is updating your board..."
            : autoActions is { Count: > 0 }
                ? "Kora is updating your board..."
            : "Kora returned an empty response. Please try again.";
    }

    private void ReplaceLastAssistantMessage(string content)
    {
        var message = Messages.LastOrDefault(item => string.Equals(item.Role, AssistantRole, StringComparison.OrdinalIgnoreCase));
        if (message is null)
        {
            Messages.Add(new AiChatMessageItem(AssistantRole, content));
            return;
        }

        message.Content = content;
    }

    private void RefreshInputCommands()
    {
        OnPropertyChanged(nameof(CanStartAiRequest));
        OnPropertyChanged(nameof(CanSendPrompt));
        (SendCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
        (EstimateCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
    }

    private static AiBillingPresentationMode ToPresentationMode(ClientBillingSnapshot snapshot) => snapshot.State switch
    {
        ClientBillingState.LocalOpen => AiBillingPresentationMode.Local,
        ClientBillingState.CloudOpen => snapshot.HasAiAssistant ? AiBillingPresentationMode.CloudOpen : AiBillingPresentationMode.Unavailable,
        ClientBillingState.Active => snapshot.HasAiAssistant ? AiBillingPresentationMode.Metered : AiBillingPresentationMode.Locked,
        ClientBillingState.Required or ClientBillingState.PastDue => AiBillingPresentationMode.Locked,
        _ => AiBillingPresentationMode.Unavailable
    };

    private string LockedAiMessage => _backendSessionService.UsesServerSignIn
        ? "Your server does not allow AI for this account."
        : "Kora AI is included with the Personal plan. Upgrade to use hosted AI in cloud mode.";

    private string FormatSnapshotStatus(ClientBillingSnapshot snapshot, AiBillingPresentationMode presentationMode)
    {
        if (snapshot.State == ClientBillingState.CloudOpen)
            return snapshot.HasAiAssistant ? "Kora is available on your server." : "Kora is disabled on your server.";

        if (_backendSessionService.UsesServerSignIn && snapshot.State == ClientBillingState.Unavailable)
            return "Could not verify Kora access. Check your connection and retry.";

        if (presentationMode == AiBillingPresentationMode.Locked && !snapshot.HasAiAssistant)
        {
            return LockedAiMessage;
        }

        return snapshot.Message;
    }

    private int GetVisibleCreditsRemaining()
    {
        var remaining = _aiCredits?.TotalRemaining ?? _usage?.Remaining ?? 0;
        return Math.Max(0, remaining - PendingReservedCredits);
    }

    private void RefreshCreditDisplay()
    {
        OnPropertyChanged(nameof(HasPendingHold));
        OnPropertyChanged(nameof(PendingHoldText));
        OnPropertyChanged(nameof(CreditsRemainingText));
        OnPropertyChanged(nameof(CreditsUsedText));
        OnPropertyChanged(nameof(CreditsReservedText));
        OnPropertyChanged(nameof(IncludedCreditsText));
        OnPropertyChanged(nameof(PurchasedCreditsText));
        OnPropertyChanged(nameof(IsOutOfAiCredits));
        OnPropertyChanged(nameof(ShowNoAiCreditsWarning));
        OnPropertyChanged(nameof(CanStartAiRequest));
        OnPropertyChanged(nameof(CanSendPrompt));
        OnPropertyChanged(nameof(NoAiCreditsMessage));
        RefreshInputCommands();
    }

    // Retain one presentation frame until the authoritative wallet arrives. This never
    // changes balances, authorizes spending, or invents the eventual charged quantity.
    private CreditTransition? _creditTransition;
    private CreditTransition? CurrentCreditTransition => _creditTransition is { } transition
        && IsCloudMode() && transition.Account.AccountId == _backendSessionService.GetRememberedUser()?.Id
        && transition.Account.AuthenticationGeneration == _backendSessionService.AuthenticationGeneration
            ? transition : null;

    private void PreserveCreditDisplayUntilRefresh(KoraRequestOwner owner)
    {
        if (!owner.Cloud || !IsRequestOwnerCurrent(owner) || PendingReservedCredits <= 0) return;
        _creditTransition = new(owner.Account, CreditsRemainingText, CreditsUsedText, CreditsReservedText,
            PendingHoldText, HasPendingHold);
    }

    private sealed record CreditTransition(ClientBillingAccountContext Account, string Remaining,
        string Used, string Reserved, string Hold, bool HasHold);

    private static void ReplaceCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> values)
    {
        target.Clear();
        foreach (var value in values)
        {
            target.Add(value);
        }
    }

    private string FormatFriendlyError(Exception ex)
    {
        if (IsTimeoutLike(ex))
        {
            return TimeoutMessage;
        }

        if (ex is KanbanApiException apiException)
        {
            if (AiRegionUnavailableException.IsRegionalRejection(apiException))
            {
                return RegionalMessage(apiException.Code);
            }

            if (_backendSessionService.UsesServerSignIn && apiException.StatusCode == System.Net.HttpStatusCode.PaymentRequired)
                return CloudAccessMessages.ForServer(apiException.Feature, apiException.Code, apiException.BillingState, apiException.Message);

            return apiException.Feature switch
            {
                "workspace_access" => "Subscribe to use cloud workspace and hosted AI.",
                "ai_assistant" => "AI Assistant is not included with this plan.",
                "ai_credits" => "You're out of AI credits. Buy more credits to continue.",
                "max_boards" => "Your current plan has reached its board limit.",
                _ => apiException.Message
            };
        }

        return ex.Message;
    }

    private const string TimeoutMessage = "The assistant took too long. Try again, start a new chat, or reduce context.";

    private static bool IsTimeoutLike(Exception ex) =>
        ex is TimeoutException or TaskCanceledException or OperationCanceledException;

    private static string FormatCredits(int credits)
        => credits >= int.MaxValue / 2 ? "unlimited" : credits.ToString("N0");

    private static bool IsTaskActivityAction(string name) =>
        (string.Equals(name, "post_task_activity_update", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "delete_task_activity_update", StringComparison.OrdinalIgnoreCase));

    private static int GetActionTaskId(AiPendingAction action) =>
        action.Arguments.ValueKind == JsonValueKind.Object
        && action.Arguments.TryGetProperty("taskId", out var taskId)
        && taskId.TryGetInt32(out var value)
            ? value
            : 0;

    private static int GetActionTaskId(AiPendingActionItem action) =>
        action.Arguments.ValueKind == JsonValueKind.Object
        && action.Arguments.TryGetProperty("taskId", out var taskId)
        && taskId.TryGetInt32(out var value)
            ? value
            : 0;

    private static int GetActionTaskId(AiConversationActionDto action) =>
        action.Arguments.ValueKind == JsonValueKind.Object
        && action.Arguments.TryGetProperty("taskId", out var taskId)
        && taskId.TryGetInt32(out var value)
            ? value
            : 0;

    private static string CreateConversationTitle(string content)
    {
        var firstLine = content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim()
            ?? "New chat";
        return firstLine.Length <= 64 ? firstLine : $"{firstLine[..61]}...";
    }
}

public sealed class AiPendingActionItem : Observable
{
    private bool _isApplied;
    private bool _isBusy;
    private string _status = "Review before applying.";
    private string _executionStatus = "pending";

    public AiPendingActionItem(AiPendingAction action)
    {
        Name = action.Name;
        Description = string.IsNullOrWhiteSpace(action.Description)
            ? FormatActionName(action.Name)
            : action.Description;
        Arguments = action.Arguments.Clone();
        if (string.Equals(action.Name, "post_task_activity_update", StringComparison.OrdinalIgnoreCase)
            && Arguments.TryGetProperty("taskId", out var taskId)
            && taskId.TryGetInt32(out var taskIdValue))
        {
            Description = $"Post activity update to task #{taskIdValue}.";
        }
        else if (string.Equals(action.Name, "delete_task_activity_update", StringComparison.OrdinalIgnoreCase)
            && Arguments.TryGetProperty("taskId", out var deleteTaskId)
            && deleteTaskId.TryGetInt32(out var deleteTaskIdValue))
        {
            Description = $"Delete activity update from task #{deleteTaskIdValue}.";
        }
    }

    public AiPendingActionItem(AiConversationActionDto action)
    {
        ConversationActionId = action.Id;
        Name = action.Name;
        Description = string.IsNullOrWhiteSpace(action.Description)
            ? FormatActionName(action.Name)
            : action.Description;
        Arguments = action.Arguments.Clone();
        _executionStatus = string.IsNullOrWhiteSpace(action.Status) ? "pending" : action.Status;
        _isApplied = string.Equals(_executionStatus, "applied", StringComparison.OrdinalIgnoreCase);
        _isBusy = string.Equals(_executionStatus, "executing", StringComparison.OrdinalIgnoreCase);
        Status = string.IsNullOrWhiteSpace(action.ResultContent)
            ? FormatExecutionStatus(_executionStatus)
            : action.ResultContent;
        if (string.Equals(action.Name, "post_task_activity_update", StringComparison.OrdinalIgnoreCase)
            && Arguments.TryGetProperty("taskId", out var taskId)
            && taskId.TryGetInt32(out var taskIdValue))
        {
            Description = $"Post activity update to task #{taskIdValue}.";
        }
        else if (string.Equals(action.Name, "delete_task_activity_update", StringComparison.OrdinalIgnoreCase)
            && Arguments.TryGetProperty("taskId", out var deleteTaskId)
            && deleteTaskId.TryGetInt32(out var deleteTaskIdValue))
        {
            Description = $"Delete activity update from task #{deleteTaskIdValue}.";
        }
    }

    public long? ConversationActionId { get; }

    public string Name { get; }

    public string Description { get; }

    public JsonElement Arguments { get; }

    public bool IsApplied
    {
        get => _isApplied;
        set
        {
            if (SetProperty(ref _isApplied, value))
            {
                OnPropertyChanged(nameof(CanApply));
                OnPropertyChanged(nameof(ApplyButtonText));
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanApply));
                OnPropertyChanged(nameof(ApplyButtonText));
            }
        }
    }

    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    public bool CanApply =>
        !IsBusy &&
        !IsApplied &&
        string.Equals(_executionStatus, "pending", StringComparison.OrdinalIgnoreCase);

    public string ApplyButtonText => _executionStatus.ToLowerInvariant() switch
    {
        "executing" => "Applying",
        "failed" => "Failed",
        "execution_unknown" => "Verify result",
        "applied" => "Applied",
        _ => IsApplied ? "Applied" : IsBusy ? "Applying" : "Apply"
    };

    public void ApplyExecutionState(AiConversationActionDto action)
    {
        _executionStatus = string.IsNullOrWhiteSpace(action.Status) ? "pending" : action.Status;
        IsApplied = string.Equals(_executionStatus, "applied", StringComparison.OrdinalIgnoreCase);
        IsBusy = string.Equals(_executionStatus, "executing", StringComparison.OrdinalIgnoreCase);
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(ApplyButtonText));
    }

    private static string FormatExecutionStatus(string status) => status.ToLowerInvariant() switch
    {
        "executing" => "This action is being applied.",
        "failed" => "This action failed and will not be applied again automatically.",
        "execution_unknown" => "Execution was interrupted. Verify the board before requesting this action again.",
        "applied" => "Action applied.",
        _ => "Review before applying."
    };

    private static string FormatActionName(string name) =>
        name.Replace('_', ' ');
}
