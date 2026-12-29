using KanbanTasker.WinUI.Helpers;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Shared.Dto;
using System.Collections.ObjectModel;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoardSubscriptionLifecycleTests
{
    [Fact]
    public void ColumnResetDetachesRetainedOldColumnsAndObservesNewColumns()
    {
        var oldColumn = Column(1);
        var columns = new ObservableCollection<PresentationColumn> { oldColumn };
        var changed = new List<object?>();
        var collectionChanges = 0;
        using var subscription = new BoardColumnSubscriptions(
            columns, (_, _) => collectionChanges++, (sender, _) => changed.Add(sender));

        columns.Clear();
        oldColumn.ColumnName = "Retired";
        Assert.Empty(changed);
        var newColumn = Column(2);
        columns.Add(newColumn);
        newColumn.ColumnName = "Current";

        Assert.Equal(2, collectionChanges);
        Assert.Same(newColumn, Assert.Single(changed));
    }

    [Fact]
    public void ColumnAddRemoveReplaceAndMoveKeepExactlyOneCurrentHandler()
    {
        var first = Column(1);
        var second = Column(2);
        var replacement = Column(3);
        var columns = new ObservableCollection<PresentationColumn> { first };
        var changed = new List<object?>();
        var collectionChanges = 0;
        using var subscription = new BoardColumnSubscriptions(
            columns, (_, _) => collectionChanges++, (sender, _) => changed.Add(sender));

        columns.Add(second);
        second.Position++;
        columns.Move(1, 0);
        second.Position++;
        columns[1] = replacement;
        first.Position++;
        replacement.MaxTaskLimit++;
        columns.Remove(second);
        second.Position++;

        Assert.Equal(4, collectionChanges);
        Assert.Equal(new object?[] { second, second, replacement }, changed);
    }

    [Fact]
    public void NonemptyResetRebindsOnlyTheCurrentColumnInstances()
    {
        var oldColumn = Column(1);
        var currentColumn = Column(2);
        var columns = new ResettableColumns { oldColumn };
        var changed = new List<object?>();
        using var subscription = new BoardColumnSubscriptions(
            columns, (_, _) => { }, (sender, _) => changed.Add(sender));

        columns.ResetTo(currentColumn);
        oldColumn.Position++;
        currentColumn.Position++;

        Assert.Same(currentColumn, Assert.Single(changed));
    }

    [Fact]
    public void DuplicateColumnReferencesRetainOneHandlerUntilLastRemoval()
    {
        var column = Column(1);
        var columns = new ObservableCollection<PresentationColumn> { column, column };
        var notifications = 0;
        using var subscription = new BoardColumnSubscriptions(
            columns, (_, _) => { }, (_, _) => notifications++);

        column.Position++;
        columns.RemoveAt(0);
        column.Position++;
        columns.RemoveAt(0);
        column.Position++;

        Assert.Equal(2, notifications);
    }

    [Fact]
    public void DisposedColumnOwnerCannotObserveRetiredOrNewColumns()
    {
        var column = Column(1);
        var columns = new ObservableCollection<PresentationColumn> { column };
        var notifications = 0;
        var subscription = new BoardColumnSubscriptions(
            columns, (_, _) => notifications++, (_, _) => notifications++);

        columns.Clear();
        notifications = 0;
        subscription.Dispose();
        subscription.Dispose();
        column.Position++;
        var added = Column(2);
        columns.Add(added);
        added.Position++;

        Assert.Equal(0, notifications);
    }

    [Fact]
    public void ReloadAndReplacementOwnersDoNotDuplicateOrRetainSubscriptions()
    {
        var oldColumn = Column(1);
        var oldColumns = new ObservableCollection<PresentationColumn> { oldColumn };
        var currentColumn = Column(2);
        var currentColumns = new ObservableCollection<PresentationColumn> { currentColumn };
        var notifications = 0;
        var first = new BoardColumnSubscriptions(oldColumns, (_, _) => { }, (_, _) => notifications++);
        first.Dispose();
        using (var reload = new BoardColumnSubscriptions(oldColumns, (_, _) => { }, (_, _) => notifications++))
        {
            oldColumn.Position++;
            Assert.Equal(1, notifications);
        }

        using var replacement = new BoardColumnSubscriptions(
            currentColumns, (_, _) => notifications++, (_, _) => notifications++);
        oldColumn.Position++;
        oldColumns.Add(Column(3));
        currentColumn.Position++;
        Assert.Equal(2, notifications);
    }

    [Fact]
    public void AlreadyDispatchedColumnCallbackCannotNotifyDisposedOwner()
    {
        var column = Column(1);
        var columns = new ObservableCollection<PresentationColumn> { column };
        BoardColumnSubscriptions? subscription = null;
        column.PropertyChanged += (_, _) => subscription?.Dispose();
        var notifications = 0;
        using var owner = subscription = new BoardColumnSubscriptions(
            columns, (_, _) => { }, (_, _) => notifications++);

        column.Position++;

        Assert.Equal(0, notifications);
    }

    [Fact]
    public void PageOwnsColumnSubscriptionsUntilUnloadOrOwnerReplacement()
    {
        var source = ReadSource("WinUi.BoardView.Source");
        AssertOrdered(MethodBody(source, "private void SubscribeToViewModel()"),
            "UnsubscribeFromViewModel();", "_columnSubscriptions = new BoardColumnSubscriptions(",
            "ViewModel.Columns, Columns_CollectionChanged, Column_PropertyChanged);");
        AssertOrdered(MethodBody(source, "private void UnsubscribeFromViewModel()"),
            "_columnSubscriptions?.Dispose();", "_columnSubscriptions = null;", "if (ViewModel == null)");
        Assert.Contains("UnsubscribeFromViewModel();", MethodBody(source, "private void BoardView_Unloaded("));
        AssertOrdered(MethodBody(source, "public async Task LoadBoardAsync("),
            "UnsubscribeFromViewModel();", "ViewModel = selectedBoard;", "SubscribeToViewModel();");
        Assert.DoesNotContain("column.PropertyChanged +=", source);
        Assert.DoesNotContain("column.PropertyChanged -=", source);
    }

    private static PresentationColumn Column(int id) => new(new ColumnDto
    {
        Id = id,
        ColumnName = $"Column {id}"
    });

    private sealed class ResettableColumns : ObservableCollection<PresentationColumn>
    {
        public void ResetTo(PresentationColumn column)
        {
            Items.Clear();
            Items.Add(column);
            OnCollectionChanged(new(System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
        }
    }

    [Fact]
    public void BoardControlAttachesAndDetachesWithItsLoadedLifetime()
    {
        var source = ReadSource("WinUi.KanbanBoardControl.Source");
        var constructor = MethodBody(source, "public KanbanBoardControl()");
        Assert.Contains("Loaded += BoardControl_Loaded;", constructor);
        Assert.Contains("Unloaded += BoardControl_Unloaded;", constructor);
        var loaded = MethodBody(source, "private void BoardControl_Loaded(");
        AssertOrdered(loaded, "AttachHeaderWindow();", "QueueRetainedHeaderRestore();", "RefreshPreparedColumns();");
        AssertOrdered(MethodBody(source, "private void QueueRetainedHeaderRestore()"),
            "column.IsViewportAnchor && column.UsesBoundedHeaderWindow", "HeaderWindowChanged(ColumnsSource,");
        Assert.Contains("DetachHeaderWindow();", MethodBody(source, "private void BoardControl_Unloaded("));
        AssertOrdered(MethodBody(source, "private static void OnColumnsSourceChanged("),
            "control.AttachHeaderWindow();", "control.QueueRetainedHeaderRestore();", "control.RefreshPreparedColumns();");
    }

    [Fact]
    public void HeaderPublisherAdmissionIsLoadedCurrentAndIdempotent()
    {
        var source = ReadSource("WinUi.KanbanBoardControl.Source");
        var attach = MethodBody(source, "private void AttachHeaderWindow()");
        AssertOrdered(attach, "DetachHeaderWindow();", "if (!IsLoaded) return;", "_headerWindowSource = ColumnsSource;",
            "_headerWindowSource.CollectionChanged += HeaderWindowChanged;");
        var detach = MethodBody(source, "private void DetachHeaderWindow()");
        Assert.Contains("_horizontalRestore.ObserveUserIntent();", detach);
        Assert.Contains("_headerWindowSource.CollectionChanged -= HeaderWindowChanged;", detach);
        Assert.Contains("_headerWindowSource = null;", detach);

        var viewport = ReadSource("WinUi.KanbanBoardViewport.Source");
        var changed = MethodBody(viewport, "private void HeaderWindowChanged(");
        AssertOrdered(changed, "if (!IsLoaded", "!ReferenceEquals(sender, _headerWindowSource)",
            "!ReferenceEquals(sender, ColumnsSource)", "ColumnsSource?.Any", "_horizontalRestore.Queue");
    }

    [Fact]
    public void PageReloadRestoresAllBoardInteractionHandlersWithoutDuplicates()
    {
        var source = ReadSource("WinUi.BoardView.Source");
        Assert.Contains("Loaded += BoardView_Loaded;", MethodBody(source, "public BoardView()"));
        var loaded = MethodBody(source, "private void BoardView_Loaded(");
        Assert.Contains("AttachBoardInteractionHandlers();", loaded);
        // The reused view still holds the retired model until LoadBoardAsync receives the new owner.
        Assert.DoesNotContain("SubscribeToViewModel();", loaded);
        Assert.DoesNotContain("AttachCustomBoardColumnsSource();", loaded);
        Assert.DoesNotContain("_shell.Attach", loaded);
        var unloaded = MethodBody(source, "private void BoardView_Unloaded(");
        Assert.Contains("DetachBoardInteractionHandlers();", unloaded);
        Assert.Contains("customKanbanBoard.ColumnsSource = null;", unloaded);

        var attach = MethodBody(source, "private void AttachBoardInteractionHandlers()");
        AssertOrdered(attach, "DetachBoardInteractionHandlers();", "customKanbanBoard.CardInvoked +=");
        var detach = MethodBody(source, "private void DetachBoardInteractionHandlers()");
        foreach (var eventName in new[] { "CardInvoked", "CardMoved", "StepToggled", "CardContextActionRequested", "AddTaskRequested" })
        {
            Assert.Contains($"customKanbanBoard.{eventName} +=", attach);
            Assert.Contains($"customKanbanBoard.{eventName} -=", detach);
        }
    }

    [Fact]
    public void SameBoardReloadRestoresViewModelSubscriptionsAndCooldownFeedback()
    {
        var source = ReadSource("WinUi.BoardView.Source");
        var subscribe = MethodBody(source, "private void SubscribeToViewModel()");
        AssertOrdered(subscribe, "UnsubscribeFromViewModel();", "ViewModel.AttachmentWindowChanged +=", "UpdateLoadingOverlay();");
        var load = MethodBody(source, "public async Task LoadBoardAsync(");
        var sameBoardBranch = load.IndexOf("else", StringComparison.Ordinal);
        var subscribeAfterBranch = load.LastIndexOf("SubscribeToViewModel();", StringComparison.Ordinal);
        Assert.True(sameBoardBranch >= 0 && subscribeAfterBranch > sameBoardBranch);
        Assert.Contains("StopBoardCooldownWakeup();", MethodBody(source, "private void UnsubscribeFromViewModel()"));
    }

    [Fact]
    public void BoardLoadCheckpointsCannotInitializeOrOpenTasksOnTheReplacementModel()
    {
        var load = MethodBody(ReadSource("WinUi.BoardView.Source"), "public async Task LoadBoardAsync(");
        AssertOrdered(load, "UpdateCustomBoardProperties();", "await Task.Yield();",
            "VerifyBoardLoadOwner(selectedBoard, loadVersion, loadToken);",
            "await selectedBoard.InitializeAsync(true, loadToken);",
            "VerifyBoardLoadOwner(selectedBoard, loadVersion, loadToken);",
            "await customKanbanBoard.WaitForReadyToRevealAsync(loadToken);",
            "VerifyBoardLoadOwner(selectedBoard, loadVersion, loadToken);",
            "await selectedBoard.OpenPendingTaskAfterLoadAsync();",
            "VerifyBoardLoadOwner(selectedBoard, loadVersion, loadToken);",
            "SynchronizeTaskEditorPane();");
        Assert.DoesNotContain("await ViewModel.InitializeAsync", load);
        Assert.DoesNotContain("await ViewModel.OpenPendingTaskAfterLoadAsync", load);
    }

    [Fact]
    public void BoardLoadOwnerRequiresItsTokenVersionAndCapturedModel()
    {
        var source = ReadSource("WinUi.BoardView.Source");
        var version = MethodBody(source, "private void VerifyBoardLoadVersion(");
        AssertOrdered(version, "cancellationToken.ThrowIfCancellationRequested();",
            "loadVersion != Volatile.Read(ref _loadVersion)", "throw new OperationCanceledException(cancellationToken);");
        var guard = MethodBody(source, "private void VerifyBoardLoadOwner(");
        AssertOrdered(guard, "VerifyBoardLoadVersion(loadVersion, cancellationToken);",
            "!ReferenceEquals(ViewModel, selectedBoard)",
            "throw new OperationCanceledException(cancellationToken);");
        var load = MethodBody(source, "public async Task LoadBoardAsync(");
        AssertOrdered(load, "await Task.Yield();", "VerifyBoardLoadVersion(loadVersion, loadToken);",
            "selectedBoard.PrepareCustomBoardColumnShells();", "await Task.Yield();",
            "VerifyBoardLoadVersion(loadVersion, loadToken);", "ViewModel = selectedBoard;");
    }

    [Fact]
    public void RetiredLoadFinallyCannotReleaseTheNewLoadsSourceDeferral()
    {
        var load = MethodBody(ReadSource("WinUi.BoardView.Source"), "public async Task LoadBoardAsync(");
        var cleanup = load[load.LastIndexOf("finally", StringComparison.Ordinal)..];
        AssertOrdered(cleanup,
            "if (ReferenceEquals(Interlocked.CompareExchange(ref _boardLoadCts, null, loadCts), loadCts))",
            "_deferCustomBoardSourceAttach = false;", "loadCts.Dispose();");

        using var retired = new CancellationTokenSource();
        using var current = new CancellationTokenSource();
        CancellationTokenSource? owner = current;
        var deferred = true;
        if (ReferenceEquals(Interlocked.CompareExchange(ref owner, null, retired), retired))
        {
            deferred = false;
        }

        Assert.True(deferred);
        Assert.Same(current, owner);

        if (ReferenceEquals(Interlocked.CompareExchange(ref owner, null, current), current))
        {
            deferred = false;
        }

        Assert.False(deferred);
        Assert.Null(owner);
    }

    [Fact]
    public void UnloadInvalidationCannotRestoreOrCancelTheReloadedViewport()
    {
        var restore = new QueuedViewportRestore();
        var callbacks = new Queue<Action>();
        var restored = new List<string>();
        restore.Queue(callbacks.Enqueue, () => restored.Add("old"));
        restore.ObserveUserIntent(); // The actual DetachHeaderWindow lifecycle operation.
        restore.Queue(callbacks.Enqueue, () => restored.Add("reloaded"));

        callbacks.Dequeue()();
        Assert.Empty(restored);
        Assert.True(restore.IsQueued);
        callbacks.Dequeue()();
        Assert.Equal(new[] { "reloaded" }, restored);
        Assert.False(restore.IsQueued);
    }

    [Fact]
    public void ReloadRestoresTheRetainedAnchorPixelUnlessFreshInputSupersedesIt()
    {
        var restore = new QueuedViewportRestore();
        var callbacks = new Queue<Action>();
        var offset = 100d;
        var anchorDocumentLeft = 500d;
        var retainedAnchorPixel = 25d;
        restore.ObserveUserIntent(); // Detach; an unloaded structural change has no queued callback.
        restore.Queue(callbacks.Enqueue, () => offset += anchorDocumentLeft - offset + retainedAnchorPixel);
        callbacks.Dequeue()();
        Assert.Equal(525, offset);

        restore.ObserveUserIntent();
        restore.Queue(callbacks.Enqueue, () => offset += anchorDocumentLeft - offset + retainedAnchorPixel);
        restore.ObserveUserIntent(); // A fresh wheel/key after Loaded must win over the queued restore.
        offset = 700;
        callbacks.Dequeue()();
        Assert.Equal(700, offset);
    }

    private static string ReadSource(string name)
    {
        using var stream = typeof(BoardSubscriptionLifecycleTests).Assembly.GetManifestResourceStream(name);
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string MethodBody(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing lifecycle method: {signature}");
        var opening = source.IndexOf('{', start);
        var depth = 0;
        for (var index = opening; index < source.Length; index++)
        {
            if (source[index] == '{') depth++;
            if (source[index] == '}' && --depth == 0) return source[(opening + 1)..index];
        }
        throw new InvalidOperationException($"Unclosed lifecycle method: {signature}");
    }

    private static void AssertOrdered(string source, params string[] fragments)
    {
        source = System.Text.RegularExpressions.Regex.Replace(source, @"\s+", " ");

        var start = 0;
        foreach (var fragment in fragments)
        {
            var found = source.IndexOf(fragment, start, StringComparison.Ordinal);
            Assert.True(found >= 0, $"Missing or incorrectly ordered lifecycle operation: {fragment}");
            start = found + fragment.Length;
        }
    }
}
