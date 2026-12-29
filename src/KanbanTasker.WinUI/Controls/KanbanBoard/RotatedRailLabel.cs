using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace KanbanTasker.WinUI.Controls.KanbanBoard;

public sealed class RotatedRailLabel : UserControl
{
    private readonly Grid _textHost;
    private readonly TextBlock _textBlock;
    private readonly CompositeTransform _transform;

    public RotatedRailLabel()
    {
        _transform = new CompositeTransform { Rotation = -90 };
        _textHost = new Grid
        {
            RenderTransform = _transform,
            RenderTransformOrigin = new Point(0.5, 0.5)
        };
        _textBlock = new TextBlock
        {
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxLines = 1,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        _textHost.Children.Add(_textBlock);
        Content = _textHost;
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(RotatedRailLabel), new PropertyMetadata(string.Empty, OnTextChanged));

    protected override Size MeasureOverride(Size availableSize)
    {
        var unrotatedSize = new Size(
            double.IsInfinity(availableSize.Height) ? 160 : availableSize.Height,
            double.IsInfinity(availableSize.Width) ? 32 : availableSize.Width);
        _textHost.Measure(unrotatedSize);
        return new Size(_textHost.DesiredSize.Height, _textHost.DesiredSize.Width);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _textHost.Arrange(new Rect(
            (finalSize.Width - finalSize.Height) / 2,
            (finalSize.Height - finalSize.Width) / 2,
            finalSize.Height,
            finalSize.Width));
        return finalSize;
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RotatedRailLabel label)
        {
            label._textBlock.Text = e.NewValue as string ?? string.Empty;
        }
    }
}
