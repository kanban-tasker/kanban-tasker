using System.Xml.Linq;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoardCardAccessibilityTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void PriorityBadgeVisibilityDoesNotRemoveTheNeutralPriorityRail()
    {
        var badge = Assert.Single(CardMarkup().Descendants(),
            element => (string?)element.Attribute("Visibility") ==
                "{Binding Card.HasPriority, ElementName=Root, Converter={StaticResource BooleanToVisibilityConverter}}");

        Assert.Equal("StackPanel", badge.Name.LocalName);
        Assert.Contains(badge.Descendants(), element =>
            (string?)element.Attribute("Text") == "{Binding Card.PriorityLabel, ElementName=Root}");
        Assert.Contains(CardMarkup().Descendants(), element =>
            (string?)element.Attribute("Background") ==
                "{Binding Card.IndicatorColorKey, ElementName=Root, Converter={StaticResource PriorityBrushConverter}}");
    }

    [Fact]
    public void AgendaPriorityLabelUsesTheSameBadgeVisibilityPolicy()
    {
        var source = ReadSource("WinUi.AgendaTaskRow.Source");
        Assert.Contains("PriorityBadge.Visibility = Show(item.HasPriority)", source);
        Assert.Contains("PriorityText.Text = item.Priority", source);
        Assert.Contains("DuePanel.Visibility = Show(item.DueAt.HasValue)", source);
        Assert.Contains("PriorityBar.Background", source);
    }

    [Fact]
    public void CardIsNamedTabbableAndShowsSystemFocusVisuals()
    {
        var root = CardMarkup().Root!;
        Assert.Equal("True", (string?)root.Attribute("IsTabStop"));
        Assert.Equal("True", (string?)root.Attribute("UseSystemFocusVisuals"));
        Assert.Equal("CardControl_KeyDown", (string?)root.Attribute("KeyDown"));
        Assert.Equal("{Binding Card.Title, ElementName=Root}",
            (string?)root.Attribute("AutomationProperties.Name"));
    }

    [Fact]
    public void StepCheckboxHasItsOwnTitleAndRetainsItsToggleHandlers()
    {
        var checkbox = Assert.Single(CardMarkup().Descendants(),
            element => element.Name.LocalName == "CheckBox");
        Assert.Equal("{x:Bind Title, Mode=OneTime}",
            (string?)checkbox.Attribute("AutomationProperties.Name"));
        Assert.Equal("CardStepCheckBox_Click", (string?)checkbox.Attribute("Click"));
        Assert.Equal("CardStepCheckBox_Tapped", (string?)checkbox.Attribute("Tapped"));
        Assert.Equal("{x:Bind IsComplete, Mode=OneWay}", (string?)checkbox.Attribute("IsChecked"));
    }

    [Fact]
    public void OnlyRootEnterOrSpaceInvokesTheCardNotBubbledChildInput()
    {
        var keyboard = MethodBody(CardSource(), "private void CardControl_KeyDown(");
        Assert.Contains("!ReferenceEquals(e.OriginalSource, this)", keyboard);
        Assert.Contains("e.Key is not (VirtualKey.Enter or VirtualKey.Space)", keyboard);
        AssertOrdered(keyboard, "return;", "InvokeCard();", "e.Handled = true;");
    }

    [Fact]
    public void PointerAndKeyboardShareLoadedEnabledInvocationWithGestureLocalControlFiltering()
    {
        var source = CardSource();
        AssertOrdered(MethodBody(source, "private void CardRoot_Tapped("),
            "e.OriginalSource as DependencyObject", "if (source is ButtonBase) return;", "InvokeCard();");
        var invoke = MethodBody(source, "private void InvokeCard()");
        Assert.Contains("IsLoaded && IsEnabled && Card is { } card", invoke);
        Assert.Contains("CardInvoked?.Invoke(this, new KanbanCardInvokedEventArgs(card));", invoke);
        Assert.DoesNotContain("_suppressNextTap", source);
        var expansion = MethodBody(source, "private async void MoreSteps_Click(");
        Assert.Contains("checklist.ToggleExpansionCommand.ExecuteAsync(null)", expansion);
        Assert.DoesNotContain("InvokeCard", expansion);
    }

    [Fact]
    public void AutomationInvokePreservesChildPeersAndRejectsDisabledOrRecycledCards()
    {
        var source = CardSource();
        Assert.Contains("OnCreateAutomationPeer() => new KanbanCardAutomationPeer(this)", source);
        Assert.Contains(": FrameworkElementAutomationPeer(owner), IInvokeProvider", source);
        Assert.Contains("AutomationControlType.ListItem", source);
        Assert.Contains("private const int ElementNotEnabledHResult = unchecked((int)0x80040200);", source);
        Assert.DoesNotContain("ElementNotEnabledException", source);
        Assert.Contains("patternInterface == PatternInterface.Invoke ? this : base.GetPatternCore(patternInterface)", source);
        Assert.DoesNotContain("GetChildrenCore", source);
        AssertOrdered(MethodBody(source, "public void Invoke()"),
            "if (!IsEnabled())", "throw new COMException(\"The card is disabled.\", ElementNotEnabledHResult);",
            "var card = owner.Card;", "owner.DispatcherQueue.TryEnqueue",
            "if (ReferenceEquals(owner.Card, card))", "owner.InvokeCard();");
    }

    [Fact]
    public void CardKeepsItsOriginalPointerDragSurfaceAndSourceIdentity()
    {
        var card = Assert.Single(CardMarkup().Descendants(),
            element => (string?)element.Attribute(Xaml + "Name") == "CardRoot");
        Assert.Equal("Border", card.Name.LocalName);
        Assert.Equal("{Binding CanDragCard, ElementName=Root}", (string?)card.Attribute("CanDrag"));
        Assert.Equal("CardRoot_DragStarting", (string?)card.Attribute("DragStarting"));
        Assert.Equal("CardRoot_Tapped", (string?)card.Attribute("Tapped"));
        var drag = MethodBody(CardSource(), "private void CardRoot_DragStarting(");
        Assert.Contains("if (!CanDragCard || Card is not { } card)", drag);
        Assert.Contains("args.Data.Properties[KanbanColumnControl.DragFormat] = card.Id;", drag);
        Assert.Contains("args.Data.Properties[KanbanColumnControl.DragSourceColumnFormat] = column.Id;", drag);
    }

    private static XDocument CardMarkup() => XDocument.Parse(ReadSource("WinUi.KanbanCardControl.Xaml"));

    private static string CardSource() => ReadSource("WinUi.KanbanCardControl.Source");

    private static string ReadSource(string name)
    {
        using var stream = typeof(BoardCardAccessibilityTests).Assembly.GetManifestResourceStream(name);
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string MethodBody(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing card method: {signature}");
        var opening = source.IndexOf('{', start);
        var depth = 0;
        for (var index = opening; index < source.Length; index++)
        {
            if (source[index] == '{') depth++;
            if (source[index] == '}' && --depth == 0) return source[(opening + 1)..index];
        }
        throw new InvalidOperationException($"Unclosed card method: {signature}");
    }

    private static void AssertOrdered(string source, params string[] fragments)
    {
        var start = 0;
        foreach (var fragment in fragments)
        {
            var found = source.IndexOf(fragment, start, StringComparison.Ordinal);
            Assert.True(found >= 0, $"Missing or incorrectly ordered card operation: {fragment}");
            start = found + fragment.Length;
        }
    }
}
