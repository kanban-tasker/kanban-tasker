using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Xaml.Interactivity;

namespace KanbanTasker.WinUI.Behaviors
{
    public sealed class HoverCardBehavior : Behavior<Border>
    {
        public static readonly DependencyProperty HoverBackgroundResourceKeyProperty =
            DependencyProperty.Register(
                nameof(HoverBackgroundResourceKey),
                typeof(string),
                typeof(HoverCardBehavior),
                new PropertyMetadata("CardBackgroundFillColorSecondaryBrush"));

        public static readonly DependencyProperty HoverBorderBrushResourceKeyProperty =
            DependencyProperty.Register(
                nameof(HoverBorderBrushResourceKey),
                typeof(string),
                typeof(HoverCardBehavior),
                new PropertyMetadata("ControlStrokeColorDefaultBrush"));

        public static readonly DependencyProperty SelectedBackgroundResourceKeyProperty =
            DependencyProperty.Register(
                nameof(SelectedBackgroundResourceKey),
                typeof(string),
                typeof(HoverCardBehavior),
                new PropertyMetadata("CardBackgroundFillColorSecondaryBrush"));

        public static readonly DependencyProperty SelectedBorderBrushResourceKeyProperty =
            DependencyProperty.Register(
                nameof(SelectedBorderBrushResourceKey),
                typeof(string),
                typeof(HoverCardBehavior),
                new PropertyMetadata("AccentFillColorDefaultBrush"));

        private Brush? _originalBackground;
        private Brush? _originalBorderBrush;
        private SelectorItem? _selectorItem;
        private long _selectionCallbackToken;
        private bool _isPointerOver;

        public string HoverBackgroundResourceKey
        {
            get => (string)GetValue(HoverBackgroundResourceKeyProperty);
            set => SetValue(HoverBackgroundResourceKeyProperty, value);
        }

        public string HoverBorderBrushResourceKey
        {
            get => (string)GetValue(HoverBorderBrushResourceKeyProperty);
            set => SetValue(HoverBorderBrushResourceKeyProperty, value);
        }

        public string SelectedBackgroundResourceKey
        {
            get => (string)GetValue(SelectedBackgroundResourceKeyProperty);
            set => SetValue(SelectedBackgroundResourceKeyProperty, value);
        }

        public string SelectedBorderBrushResourceKey
        {
            get => (string)GetValue(SelectedBorderBrushResourceKeyProperty);
            set => SetValue(SelectedBorderBrushResourceKeyProperty, value);
        }

        protected override void OnAttached()
        {
            base.OnAttached();

            if (AssociatedObject == null)
            {
                return;
            }

            _originalBackground = AssociatedObject.Background;
            _originalBorderBrush = AssociatedObject.BorderBrush;
            AssociatedObject.Loaded += OnLoaded;
            AssociatedObject.PointerEntered += OnPointerEntered;
            AssociatedObject.PointerExited += OnPointerExited;
            AssociatedObject.Unloaded += OnUnloaded;
        }

        protected override void OnDetaching()
        {
            if (AssociatedObject != null)
            {
                AssociatedObject.Loaded -= OnLoaded;
                AssociatedObject.PointerEntered -= OnPointerEntered;
                AssociatedObject.PointerExited -= OnPointerExited;
                AssociatedObject.Unloaded -= OnUnloaded;
                Restore();
            }

            DetachSelectionTracking();
            base.OnDetaching();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            AttachSelectionTracking();
            ApplyState();
        }

        private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
        {
            _isPointerOver = true;
            ApplyState();
        }

        private void OnPointerExited(object sender, PointerRoutedEventArgs e)
        {
            _isPointerOver = false;
            ApplyState();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _isPointerOver = false;
            DetachSelectionTracking();
            Restore();
        }

        private void AttachSelectionTracking()
        {
            if (AssociatedObject == null || _selectorItem != null)
            {
                return;
            }

            _selectorItem = FindAncestor<SelectorItem>(AssociatedObject);
            if (_selectorItem != null)
            {
                _selectionCallbackToken = _selectorItem.RegisterPropertyChangedCallback(
                    SelectorItem.IsSelectedProperty,
                    (_, _) => ApplyState());
            }
        }

        private void DetachSelectionTracking()
        {
            if (_selectorItem != null && _selectionCallbackToken != 0)
            {
                _selectorItem.UnregisterPropertyChangedCallback(SelectorItem.IsSelectedProperty, _selectionCallbackToken);
            }

            _selectorItem = null;
            _selectionCallbackToken = 0;
        }

        private void ApplyState()
        {
            if (AssociatedObject == null)
            {
                return;
            }

            var isSelected = _selectorItem?.IsSelected == true;
            AssociatedObject.Background = isSelected
                ? ResolveBrush(SelectedBackgroundResourceKey) ?? _originalBackground
                : _isPointerOver
                    ? ResolveBrush(HoverBackgroundResourceKey) ?? _originalBackground
                    : _originalBackground;
            AssociatedObject.BorderBrush = isSelected
                ? ResolveBrush(SelectedBorderBrushResourceKey) ?? _originalBorderBrush
                : _isPointerOver
                    ? ResolveBrush(HoverBorderBrushResourceKey) ?? _originalBorderBrush
                    : _originalBorderBrush;
        }

        private void Restore()
        {
            if (AssociatedObject == null)
            {
                return;
            }

            AssociatedObject.Background = _originalBackground;
            AssociatedObject.BorderBrush = _originalBorderBrush;
        }

        private static Brush? ResolveBrush(string key)
        {
            if (global::Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(key, out var value) &&
                value is Brush brush)
            {
                return brush;
            }

            return null;
        }

        private static T? FindAncestor<T>(DependencyObject element)
            where T : DependencyObject
        {
            var current = VisualTreeHelper.GetParent(element);
            while (current != null)
            {
                if (current is T match)
                {
                    return match;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            return null;
        }
    }
}
