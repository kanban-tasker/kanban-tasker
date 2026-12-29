using System.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Microsoft.UI.Input;

namespace KanbanTasker.WinUI.Helpers;

/// <summary>Loads an adjacent page on real scroll intent without consuming native scrolling or focus.</summary>
public static class IncrementalScroll
{
    public static readonly DependencyProperty CommandProperty = DependencyProperty.RegisterAttached(
        "Command", typeof(ICommand), typeof(IncrementalScroll), new PropertyMetadata(null, CommandChanged));

    public static readonly DependencyProperty PreviousCommandProperty = DependencyProperty.RegisterAttached(
        "PreviousCommand", typeof(ICommand), typeof(IncrementalScroll), new PropertyMetadata(null, CommandChanged));

    public static readonly DependencyProperty HasErrorProperty = DependencyProperty.RegisterAttached(
        "HasError", typeof(bool), typeof(IncrementalScroll), new PropertyMetadata(false));

    public static readonly DependencyProperty HorizontalProperty = DependencyProperty.RegisterAttached(
        "Horizontal", typeof(bool), typeof(IncrementalScroll), new PropertyMetadata(false));

    public static readonly DependencyProperty PassUserIntentProperty = DependencyProperty.RegisterAttached(
        "PassUserIntent", typeof(bool), typeof(IncrementalScroll), new PropertyMetadata(false));

    private static readonly DependencyProperty SubscriptionProperty = DependencyProperty.RegisterAttached(
        "Subscription", typeof(Subscription), typeof(IncrementalScroll), new PropertyMetadata(null));
    private static readonly DependencyProperty UserIntentObserverProperty = DependencyProperty.RegisterAttached(
        "UserIntentObserver", typeof(System.Action), typeof(IncrementalScroll), new PropertyMetadata(null));
    internal static void SetUserIntentObserver(DependencyObject target, System.Action observer) => target.SetValue(UserIntentObserverProperty, observer);

    public static ICommand? GetCommand(DependencyObject target) => (ICommand?)target.GetValue(CommandProperty);
    public static void SetCommand(DependencyObject target, ICommand? value) => target.SetValue(CommandProperty, value);
    public static ICommand? GetPreviousCommand(DependencyObject target) => (ICommand?)target.GetValue(PreviousCommandProperty);
    public static void SetPreviousCommand(DependencyObject target, ICommand? value) => target.SetValue(PreviousCommandProperty, value);
    public static bool GetHasError(DependencyObject target) => (bool)target.GetValue(HasErrorProperty);
    public static void SetHasError(DependencyObject target, bool value) => target.SetValue(HasErrorProperty, value);
    public static bool GetHorizontal(DependencyObject target) => (bool)target.GetValue(HorizontalProperty);
    public static void SetHorizontal(DependencyObject target, bool value) => target.SetValue(HorizontalProperty, value);
    public static bool GetPassUserIntent(DependencyObject target) => (bool)target.GetValue(PassUserIntentProperty);
    public static void SetPassUserIntent(DependencyObject target, bool value) => target.SetValue(PassUserIntentProperty, value);

    private static void CommandChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement element) return;
        if (element.GetValue(SubscriptionProperty) is Subscription old) old.Dispose();
        element.SetValue(SubscriptionProperty, GetCommand(element) is not null || GetPreviousCommand(element) is not null
            ? new Subscription(element) : null);
    }

    private sealed class Subscription : System.IDisposable
    {
        private readonly FrameworkElement _element;
        private readonly PointerEventHandler _wheelHandler;
        private readonly PointerEventHandler _pressedHandler;
        private readonly PointerEventHandler _movedHandler;
        private readonly KeyEventHandler _keyHandler;
        private ScrollViewer? _scroll;
        private double _lastOffset;
        private double _lastPointerPosition;
        private bool _scrollBarGesture;
        private readonly ScrollbarPressIntent _scrollbarPress = new();
        private bool _precedingIntent;
        private System.DateTimeOffset _intentExpires;

        public Subscription(FrameworkElement element)
        {
            _element = element;
            _wheelHandler = WheelChanged;
            _pressedHandler = PointerPressed;
            _movedHandler = PointerMoved;
            _keyHandler = KeyDown;
            element.Loaded += Loaded;
            element.Unloaded += Unloaded;
            element.AddHandler(UIElement.KeyDownEvent, _keyHandler, true);
            element.AddHandler(UIElement.PointerWheelChangedEvent, _wheelHandler, true);
            element.AddHandler(UIElement.PointerPressedEvent, _pressedHandler, true);
            element.AddHandler(UIElement.PointerMovedEvent, _movedHandler, true);
            if (element.IsLoaded) Attach();
        }

        private void Loaded(object sender, RoutedEventArgs args) => Attach();
        private void Unloaded(object sender, RoutedEventArgs args) => Detach();

        private void Attach()
        {
            Detach();
            _scroll = FindScroll(_element);
            if (_scroll is null) return;
            _lastOffset = Offset;
            _scroll.ViewChanged += ViewChanged;
        }

        private void Detach()
        {
            if (_scroll is not null) _scroll.ViewChanged -= ViewChanged;
            _scroll = null;
            _intentExpires = default;
            _scrollbarPress.Cancel();
        }

        private double Offset => GetHorizontal(_element) ? _scroll!.HorizontalOffset : _scroll!.VerticalOffset;
        private double Extent => GetHorizontal(_element) ? _scroll!.ScrollableWidth : _scroll!.ScrollableHeight;

        private void ViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
        {
            if (_scrollbarPress.IsPending)
            {
                var previousOffset = _lastOffset;
                _lastOffset = Offset;
                if (!_scrollbarPress.TryResolveDirection(previousOffset, Offset, System.DateTimeOffset.UtcNow, out var preceding)) return;
                RecordIntent(preceding);
                LoadAtEdge();
                return;
            }
            var advanced = _precedingIntent ? Offset < _lastOffset : Offset > _lastOffset;
            _lastOffset = Offset;
            if (advanced) LoadAtEdge();
        }

        private void WheelChanged(object sender, PointerRoutedEventArgs args)
        {
            var properties = args.GetCurrentPoint(_element).Properties;
            if (!ScrollInputIntent.TryGetWheelDirection(properties.MouseWheelDelta,
                properties.IsHorizontalMouseWheel, GetHorizontal(_element), out var preceding)) return;
            RecordIntent(preceding);
            LoadAtEdge();
        }

        private void KeyDown(object sender, KeyRoutedEventArgs args)
        {
            if (IsEditor(args.OriginalSource as DependencyObject)) return;
            var forward = args.Key is VirtualKey.End or VirtualKey.PageDown
                || args.Key == (GetHorizontal(_element) ? VirtualKey.Right : VirtualKey.Down);
            var preceding = args.Key is VirtualKey.Home or VirtualKey.PageUp
                || args.Key == (GetHorizontal(_element) ? VirtualKey.Left : VirtualKey.Up);
            if (!forward && !preceding) return;
            RecordIntent(preceding);
            LoadAtEdge();
        }

        private void PointerPressed(object sender, PointerRoutedEventArgs args)
        {
            var point = args.GetCurrentPoint(_element).Position;
            _lastPointerPosition = GetHorizontal(_element) ? point.X : point.Y;
            _scrollBarGesture = HasScrollBarAncestor(args.OriginalSource as DependencyObject);
            _scrollbarPress.Arm(_scrollBarGesture, System.DateTimeOffset.UtcNow);
            ScrollInputIntent.ObserveScrollbarPress(_scrollBarGesture,
                _element.GetValue(UserIntentObserverProperty) as System.Action);
        }

        private void PointerMoved(object sender, PointerRoutedEventArgs args)
        {
            var point = args.GetCurrentPoint(_element).Position;
            var position = GetHorizontal(_element) ? point.X : point.Y;
            var delta = position - _lastPointerPosition;
            _lastPointerPosition = position;
            if (!args.Pointer.IsInContact || IsEditor(args.OriginalSource as DependencyObject)) return;
            if (args.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !_scrollBarGesture) return;
            if (delta == 0) return;
            RecordIntent(_scrollBarGesture ? delta < 0 : delta > 0);
            // Underfilled content cannot raise ViewChanged; the gesture must still reach the next page.
            LoadAtEdge();
        }

        private static bool HasScrollBarAncestor(DependencyObject? element)
        {
            while (element is not null)
            {
                if (element is ScrollBar) return true;
                element = VisualTreeHelper.GetParent(element);
            }
            return false;
        }

        private void RecordIntent(bool preceding)
        {
            _scrollbarPress.Cancel();
            (_element.GetValue(UserIntentObserverProperty) as System.Action)?.Invoke();
            _precedingIntent = preceding;
            _intentExpires = System.DateTimeOffset.UtcNow.Add(ScrollInputIntent.Lifetime);
        }

        private void LoadAtEdge()
        {
            if (!_element.IsLoaded || _scroll is null || GetHasError(_element) || (_precedingIntent ? Offset : Extent - Offset) > 160
                || System.DateTimeOffset.UtcNow >= _intentExpires) return;
            var command = _precedingIntent ? GetPreviousCommand(_element) : GetCommand(_element);
            if (command?.CanExecute(null) != true) return;
            _intentExpires = default;
            // Only opted-in board commands distinguish fresh input from initial/staged reads.
            command.Execute(GetPassUserIntent(_element) ? true : null);
        }

        private static bool IsEditor(DependencyObject? element)
        {
            while (element is not null)
            {
                if (element is TextBox or RichEditBox or PasswordBox or ComboBox) return true;
                element = VisualTreeHelper.GetParent(element);
            }
            return false;
        }

        private static ScrollViewer? FindScroll(DependencyObject element)
        {
            if (element is ScrollViewer scroll) return scroll;
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
                if (FindScroll(VisualTreeHelper.GetChild(element, index)) is { } found) return found;
            return null;
        }

        public void Dispose()
        {
            Detach();
            _element.Loaded -= Loaded;
            _element.Unloaded -= Unloaded;
            _element.RemoveHandler(UIElement.KeyDownEvent, _keyHandler);
            _element.RemoveHandler(UIElement.PointerWheelChangedEvent, _wheelHandler);
            _element.RemoveHandler(UIElement.PointerPressedEvent, _pressedHandler);
            _element.RemoveHandler(UIElement.PointerMovedEvent, _movedHandler);
        }
    }
}
