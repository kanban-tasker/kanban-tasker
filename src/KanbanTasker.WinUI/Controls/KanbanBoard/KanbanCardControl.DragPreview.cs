using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace KanbanTasker.WinUI.Controls.KanbanBoard;

public sealed partial class KanbanCardControl
{
    private readonly TranslateTransform _previewTransform = new();
    private Storyboard? _previewAnimation;
    private double _previewTarget;
    internal KanbanColumnControl? OwnerColumnControl { get; set; }
    internal double PreviewOffset => _previewTransform.Y;

    internal void SetDragPreview(double offset, bool hidden, bool animate = true)
    {
        Opacity = hidden ? 0 : 1;
        if (_previewTarget == offset && animate)
            return;

        var current = _previewTransform.Y;
        _previewAnimation?.Stop();
        _previewAnimation = null;
        _previewTarget = offset;
        RenderTransform = _previewTransform;
        _previewTransform.Y = offset;
        if (!animate || !new UISettings().AnimationsEnabled || Math.Abs(current - offset) < 0.1)
            return;

        var animation = new DoubleAnimation
        {
            From = current, To = offset, Duration = TimeSpan.FromMilliseconds(140),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, _previewTransform);
        Storyboard.SetTargetProperty(animation, nameof(TranslateTransform.Y));
        _previewAnimation = new Storyboard();
        _previewAnimation.Children.Add(animation);
        _previewAnimation.Begin();
    }
}
