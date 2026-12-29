using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Shared.Services;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.ViewModels;

public sealed partial class TaskSchedulerViewModel
{
    private IBackendSessionService? _scheduleSession;
    private IWorkspaceSelectionService? _scheduleWorkspace;
    private KanbanApiClient? _scheduleApi;
    private IApiAccessTokenProvider? _scheduleTokens;
    private long _scheduleOwnerGeneration;
    private bool _scheduleClosed;
    private ScheduleOwner? _scheduleOwner;
    private readonly Func<TimeZoneInfo> _timeZoneProvider;
    private TimeZoneInfo? _loadedTimeZone;

    private sealed record ScheduleOwner(ClientBillingAccountContext Account, int? SelectedWorkspace, long Generation);

    public SchedulePageCollection SchedulePages { get; } = new(retainCompleteRange: true);
    public bool UsesSchedulePaging => _agendaService is IClientAgendaPageReader { UsesCloudAgendaPaging: true };
    public bool IsScheduleResultComplete => !IsLoading && !HasLoadError
        && (!UsesSchedulePaging || SchedulePages.IsComplete);

    private void InitializeSchedulePaging(IBackendSessionService? session, IWorkspaceSelectionService? workspace,
        KanbanApiClient? api, IApiAccessTokenProvider? tokens)
    {
        _scheduleSession = session;
        _scheduleWorkspace = workspace;
        _scheduleApi = api;
        _scheduleTokens = tokens;
        SchedulePages.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(IsScheduleResultComplete));
            OnPropertyChanged(nameof(SchedulerActivityMessage));
            RefreshCommand.NotifyCanExecuteChanged();
        };
        if (_agendaService is not IClientAgendaPageReader) return;
        if (session is not null) session.SessionChanged += SchedulerSessionChanged;
        if (workspace is not null) workspace.SelectedWorkspaceChanged += SchedulerWorkspaceChanged;
    }

    private ScheduleOwner CaptureScheduleOwner() => new(new(_scheduleSession?.GetRememberedUser()?.Id,
        _scheduleSession?.AuthenticationGeneration ?? -1), _scheduleWorkspace?.CurrentWorkspaceId, _scheduleOwnerGeneration);

    private bool ScheduleOwnerCurrent(ScheduleOwner owner) => !_scheduleClosed && UsesSchedulePaging
        && owner.Generation == _scheduleOwnerGeneration && _scheduleWorkspace?.CurrentWorkspaceId == owner.SelectedWorkspace
        && _scheduleSession?.GetRememberedUser()?.Id == owner.Account.AccountId
        && _scheduleSession?.AuthenticationGeneration == owner.Account.AuthenticationGeneration;

    private void CommitScheduleOwner(ScheduleOwner owner, Action commit)
    {
        if (_scheduleSession is null || owner.Account.AccountId is not int accountId) throw new OperationCanceledException();
        _scheduleSession.CommitAccountState(accountId, owner.Account.AuthenticationGeneration, () =>
        {
            if (!ScheduleOwnerCurrent(owner)) throw new OperationCanceledException("The scheduler workspace changed.");
            commit();
        });
    }

    private async Task LoadPagedScheduleAsync(AgendaQuery query, TimeZoneInfo zone, int refreshVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var owner = CaptureScheduleOwner();
        bool ProjectionCurrent() => ScheduleOwnerCurrent(owner) && zone.Equals(_timeZoneProvider())
            && refreshVersion == Volatile.Read(ref _refreshVersion);
        _scheduleOwner = owner;
        if (owner.Account.AccountId is null) throw new UnauthorizedAccessException("Sign in to load your calendar.");
        if (query.From == query.To)
        {
            CommitScheduleOwner(owner, () =>
            {
                SchedulePages.SetEmptyRange();
                Occurrences = [];
            });
            return;
        }
        query.WorkspaceId = query.Scope == AgendaScope.Current ? owner.SelectedWorkspace : null;
        var selectedDate = SelectedDate;
        var selectedView = SelectedViewMode;
        SchedulePages.Reset(async (page, projection, seek, token) =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cancellationToken);
            return await ((IClientAgendaPageReader)_agendaService)
                .ReadSchedulePageAsync(query, page, projection, linked.Token, owner.Account, seek);
        },
            () => ProjectionCurrent()
                && selectedDate == SelectedDate && selectedView == SelectedViewMode
                && QueryText == query.Query && SelectedPriority == query.Priority
                && ExcludeCompleted == query.ExcludeCompleted && SelectedDisplayMode == query.DisplayMode);
        while (ProjectionCurrent())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SchedulePages.LoadMoreAsync();
            cancellationToken.ThrowIfCancellationRequested();
            if (SchedulePages.IsAccessDenied || SchedulePages.HasError || SchedulePages.IsComplete) break;
            if (!string.IsNullOrEmpty(SchedulePages.PreparationMessage))
                await SchedulePages.WaitForPreparationAsync(cancellationToken);
            else if (!SchedulePages.CanLoadMore) break;
        }
        PublishScheduleWindow(owner, ProjectionCurrent);
    }

    private void PublishScheduleWindow(ScheduleOwner owner, Func<bool> projectionCurrent)
    {
        if (!projectionCurrent()) return;
        try
        {
            CommitScheduleOwner(owner, () =>
            {
                if (!projectionCurrent()) return;
                if (SchedulePages.IsAccessDenied)
                {
                    RetireDeniedSchedule();
                    return;
                }
                Occurrences = new ObservableCollection<ScheduleOccurrenceDto>(SchedulePages.Items.Select(ToLocalOccurrence));
                LoadErrorMessage = string.IsNullOrEmpty(SchedulePages.PreparationMessage) ? SchedulePages.Error : string.Empty;
            });
        }
        catch (OperationCanceledException) { }
    }

    private void RetireDeniedSchedule()
    {
        _scheduleOwnerGeneration++;
        _scheduleOwner = null;
        Interlocked.Increment(ref _refreshVersion);
        CancelQueuedRefresh();
        var previous = Interlocked.Exchange(ref _refreshCancellation, null);
        previous?.Cancel();
        SchedulePages.Clear();
        Occurrences.Clear();
        if (_cloudEditorOwner is not null) SuspendCloudEditor();
        IsLoading = false;
        IsSaving = false;
        LoadErrorMessage = "This calendar is no longer accessible. Your unsent draft has not been submitted. Refresh to check access again.";
    }

    private void SchedulerSessionChanged(object? sender, BackendSessionChangedEventArgs args)
    {
        if (!UsesSchedulePaging && _scheduleOwner is null && _cloudEditorOwner is null) return;
        if (_scheduleOwner is { } owner && ScheduleOwnerCurrent(owner)) return;
        ClearOwnedSchedule();
    }

    private void SchedulerWorkspaceChanged(object? sender, EventArgs args)
    {
        if (!UsesSchedulePaging && _scheduleOwner is null && _cloudEditorOwner is null) return;
        if (_scheduleOwner is { } owner && owner.SelectedWorkspace == _scheduleWorkspace?.CurrentWorkspaceId && UsesSchedulePaging) return;
        ClearOwnedSchedule();
    }

    private void ClearOwnedSchedule()
    {
        _scheduleOwnerGeneration++;
        _scheduleOwner = null;
        Interlocked.Increment(ref _refreshVersion);
        var previous = Interlocked.Exchange(ref _refreshCancellation, null);
        previous?.Cancel();
        SchedulePages.Clear();
        Occurrences.Clear();
        CloseEditor();
        IsLoading = false;
        IsSaving = false;
    }

    private void DeactivateSchedulePaging()
    {
        _scheduleClosed = true;
        ClearOwnedSchedule();
        if (_scheduleSession is not null) _scheduleSession.SessionChanged -= SchedulerSessionChanged;
        if (_scheduleWorkspace is not null) _scheduleWorkspace.SelectedWorkspaceChanged -= SchedulerWorkspaceChanged;
    }

    public Task RefreshTimeZoneAsync()
    {
        if (_scheduleClosed) return Task.CompletedTask;
        var zone = _timeZoneProvider();
        var today = LocalDayNumber(zone);
        if (today != TodayDayNumber)
        {
            TodayDayNumber = today;
            OnPropertyChanged(nameof(TodayDayNumber));
        }
        if (zone.Equals(_loadedTimeZone)) return Task.CompletedTask;
        return RefreshAsync();
    }
}
