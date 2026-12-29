using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class HomeSubscriptionLifecycleTests
{
    [Fact]
    public void RefreshCompletionCannotRestartClockAfterUnloadOrAnotherLoad()
    {
        var loaded = MethodBody(ReadSource(), "private async void HomeView_Loaded(");
        AssertOrdered(loaded, "var generation = ++_loadedGeneration;", "await owner.RefreshAsync();",
            "generation != _loadedGeneration", "!IsLoaded", "!ReferenceEquals(owner, DataContext)",
            "return;", "_clockTimer.Tick += ClockTimer_Tick;", "_clockTimer.Start();");
    }

    [Fact]
    public void RepeatedLoadDetachesPriorOwnerAndTimerBeforeAttaching()
    {
        var loaded = MethodBody(ReadSource(), "private async void HomeView_Loaded(");
        AssertOrdered(loaded, "DetachLoadedSubscriptions();", "var owner = ViewModel;",
            "_loadedOwner = owner;", "owner.ConfigureForTodayView();", "owner.TodayWindowChanged += TodayWindowChanged;",
            "_todayScroll.ViewChanged += TodayScroll_ViewChanged;", "await owner.RefreshAsync();");
    }

    [Fact]
    public void UnloadInvalidatesCompletionAndCancelsOnlyTheAttachedOwner()
    {
        var unloaded = MethodBody(ReadSource(), "private void HomeView_Unloaded(");
        AssertOrdered(unloaded, "++_loadedGeneration;", "_todayRestore.ObserveUserIntent();",
            "_todayViewport = null;", "var owner = _loadedOwner;", "DetachLoadedSubscriptions();",
            "owner?.CancelAgendaReads();");
        Assert.DoesNotContain("ViewModel.CancelAgendaReads();", unloaded);
    }

    [Fact]
    public void DetachClearsEveryPublisherAndStopsTheClock()
    {
        var detach = MethodBody(ReadSource(), "private void DetachLoadedSubscriptions()");
        AssertOrdered(detach, "_loadedOwner.TodayWindowChanged -= TodayWindowChanged;",
            "_loadedOwner = null;", "_todayScroll.ViewChanged -= TodayScroll_ViewChanged;",
            "_todayScroll = null;", "_clockTimer.Stop();", "_clockTimer.Tick -= ClockTimer_Tick;");
    }

    private static string ReadSource()
    {
        using var stream = typeof(HomeSubscriptionLifecycleTests).Assembly.GetManifestResourceStream("WinUi.HomeView.Source");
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
        var start = 0;
        foreach (var fragment in fragments)
        {
            var found = source.IndexOf(fragment, start, StringComparison.Ordinal);
            Assert.True(found >= 0, $"Missing or incorrectly ordered lifecycle operation: {fragment}");
            start = found + fragment.Length;
        }
    }
}
