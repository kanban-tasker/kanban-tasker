using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Enums;
using KanbanTasker.Presentation.Models;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Input;
using Windows.Foundation;
using Windows.UI;

namespace KanbanTasker.WinUI.Controls.Scheduler;

public sealed partial class KanbanSchedulerControl : UserControl
{
    private const double GutterWidth = 58;
    private const double MinDayWidth = 188;
    private const int HeaderRow = 0;
    private const int SpanRow = 1;
    private const int TimedRow = 2;
    private const int MaxVisibleRangeLanes = 3;
    private const int CompactVisibleRangeLanes = 2;
    private const double CompactRangeLaneWidth = 900;
    private const double CompactRangeLaneHeight = 640;
    private const double SpanCardHeight = 38;
    private const double SpanLaneGap = 5;
    private const double SpanLaneInset = 4;
    private const double TimedCardHorizontalInset = 4;
    private const string SpanOverflowTag = "SpanOverflow";
    private static readonly string[] DayNames = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

    private readonly List<Button> _eventCardPool = [];
    private readonly List<Canvas> _dayCanvases = [];
    private readonly List<DayHeaderVisual> _dayHeaders = [];
    private readonly List<MonthCellVisual> _monthCells = [];
    private readonly Dictionary<int, IReadOnlyList<ScheduleVisualOccurrence>> _timedLayoutsByDay = [];
    private readonly HashSet<Canvas> _arrangeQueuedCanvases = [];
    private IReadOnlyList<ScheduleOccurrenceDto> _occurrences = [];
    private ScheduleTimeScale _timeScale = ScheduleLayoutCalculator.BuildDefaultTimeScale();
    private Grid? _shell;
    private Grid? _toolbar;
    private Grid? _timeBody;
    private Grid? _monthGrid;
    private Canvas? _timeGutter;
    private Grid? _timeGridLines;
    private TextBlock? _rangeTitle;
    private FrameworkElement? _content;
    private bool _shellUpdateQueued;
    private bool _dataUpdateQueued;
    private bool _isShellBuilding;
    private bool _isOccurrenceUpdateRunning;
    private int _visibleRangeLaneLimit = MaxVisibleRangeLanes;

    public KanbanSchedulerControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnSizeChanged;
        ActualThemeChanged += (_, _) => RequestShellUpdate();
    }

    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource),
        typeof(IEnumerable),
        typeof(KanbanSchedulerControl),
        new PropertyMetadata(null, OnItemsSourceChanged));

    public static readonly DependencyProperty TodayDayNumberProperty = DependencyProperty.Register(
        nameof(TodayDayNumber), typeof(int), typeof(KanbanSchedulerControl),
        new PropertyMetadata(DateOnly.FromDateTime(DateTime.Today).DayNumber, OnShellPropertyChanged));

    public int TodayDayNumber
    {
        get => (int)GetValue(TodayDayNumberProperty);
        set => SetValue(TodayDayNumberProperty, value);
    }

    public static readonly DependencyProperty SelectedDateProperty = DependencyProperty.Register(
        nameof(SelectedDate),
        typeof(DateTimeOffset),
        typeof(KanbanSchedulerControl),
        new PropertyMetadata(DateTimeOffset.Now, OnShellPropertyChanged));

    public static readonly DependencyProperty ViewModeProperty = DependencyProperty.Register(
        nameof(ViewMode),
        typeof(ScheduleViewMode),
        typeof(KanbanSchedulerControl),
        new PropertyMetadata(ScheduleViewMode.Week, OnShellPropertyChanged));

    public static readonly DependencyProperty DisplayModeProperty = DependencyProperty.Register(
        nameof(DisplayMode),
        typeof(ScheduleDisplayMode),
        typeof(KanbanSchedulerControl),
        new PropertyMetadata(ScheduleDisplayMode.All, OnToolbarPropertyChanged));

    public static readonly DependencyProperty IsLoadingProperty = DependencyProperty.Register(
        nameof(IsLoading),
        typeof(bool),
        typeof(KanbanSchedulerControl),
        new PropertyMetadata(false, OnResultStateChanged));

    public static readonly DependencyProperty IsResultCompleteProperty = DependencyProperty.Register(
        nameof(IsResultComplete),
        typeof(bool),
        typeof(KanbanSchedulerControl),
        new PropertyMetadata(true, OnResultStateChanged));

    public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(
        nameof(EmptyText),
        typeof(string),
        typeof(KanbanSchedulerControl),
        new PropertyMetadata("No scheduled tasks in this range.", OnToolbarPropertyChanged));

    public static readonly DependencyProperty OccurrenceInvokedCommandProperty = DependencyProperty.Register(
        nameof(OccurrenceInvokedCommand),
        typeof(ICommand),
        typeof(KanbanSchedulerControl),
        new PropertyMetadata(null));

    public static readonly DependencyProperty EmptySlotInvokedCommandProperty = DependencyProperty.Register(
        nameof(EmptySlotInvokedCommand),
        typeof(ICommand),
        typeof(KanbanSchedulerControl),
        new PropertyMetadata(null));

    public IEnumerable? ItemsSource
    {
        get => (IEnumerable?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public DateTimeOffset SelectedDate
    {
        get => (DateTimeOffset)GetValue(SelectedDateProperty);
        set => SetValue(SelectedDateProperty, value);
    }

    public ScheduleViewMode ViewMode
    {
        get => (ScheduleViewMode)GetValue(ViewModeProperty);
        set => SetValue(ViewModeProperty, value);
    }

    public ScheduleDisplayMode DisplayMode
    {
        get => (ScheduleDisplayMode)GetValue(DisplayModeProperty);
        set => SetValue(DisplayModeProperty, value);
    }

    public bool IsLoading
    {
        get => (bool)GetValue(IsLoadingProperty);
        set => SetValue(IsLoadingProperty, value);
    }

    public string EmptyText
    {
        get => (string)GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    public bool IsResultComplete
    {
        get => (bool)GetValue(IsResultCompleteProperty);
        set => SetValue(IsResultCompleteProperty, value);
    }

    public ICommand? OccurrenceInvokedCommand
    {
        get => (ICommand?)GetValue(OccurrenceInvokedCommandProperty);
        set => SetValue(OccurrenceInvokedCommandProperty, value);
    }

    public ICommand? EmptySlotInvokedCommand
    {
        get => (ICommand?)GetValue(EmptySlotInvokedCommandProperty);
        set => SetValue(EmptySlotInvokedCommandProperty, value);
    }

    private static void OnItemsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not KanbanSchedulerControl control)
        {
            return;
        }

        control.RefreshOccurrenceSnapshot();
        control.RequestDataUpdate();
    }

    private static void OnShellPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is KanbanSchedulerControl control)
        {
            control.RequestShellUpdate();
        }
    }

    private static void OnToolbarPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is KanbanSchedulerControl control)
        {
            control.UpdateToolbarState();
            control.UpdateEmptyState();
        }
    }

    private static void OnResultStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is KanbanSchedulerControl control)
        {
            control.UpdateEmptyState();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RefreshOccurrenceSnapshot();
        RequestShellUpdate();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _shellUpdateQueued = false;
        _dataUpdateQueued = false;
        _arrangeQueuedCanvases.Clear();
        ClearEventVisuals();
        _dayCanvases.Clear();
        _dayHeaders.Clear();
        _monthCells.Clear();
        _timedLayoutsByDay.Clear();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsLoaded || _isShellBuilding || _content == null)
        {
            return;
        }

        var nextLimit = GetMaxVisibleRangeLanes();
        if (nextLimit == _visibleRangeLaneLimit)
        {
            return;
        }

        _visibleRangeLaneLimit = nextLimit;
        if (ViewMode == ScheduleViewMode.Month)
        {
            RequestDataUpdate();
            return;
        }

        ClearAllDayHeaderEventCards();
        UpdateAllDayHeaders();
    }

    private void RequestShellUpdate()
    {
        if (!IsLoaded || _shellUpdateQueued)
        {
            return;
        }

        _shellUpdateQueued = true;
        DispatcherQueue.TryEnqueueObserved(DispatcherQueuePriority.Low, () =>
        {
            _shellUpdateQueued = false;
            if (!IsLoaded)
            {
                return;
            }

            BuildShell();
        });
    }

    private void RequestDataUpdate()
    {
        if (!IsLoaded || _dataUpdateQueued || _isShellBuilding)
        {
            return;
        }

        _dataUpdateQueued = true;
        DispatcherQueue.TryEnqueueObserved(DispatcherQueuePriority.Low, () =>
        {
            _dataUpdateQueued = false;
            if (!IsLoaded)
            {
                return;
            }

            UpdateOccurrenceLayer();
        });
    }

    private void BuildShell()
    {
        _isShellBuilding = true;
        try
        {
            ClearEventVisuals();
            _dayCanvases.Clear();
            _dayHeaders.Clear();
            _monthCells.Clear();
            _timedLayoutsByDay.Clear();

            Root.Children.Clear();
            Root.RowDefinitions.Clear();
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition());

            _toolbar = BuildToolbar();
            Root.Children.Add(_toolbar);

            _content = ViewMode == ScheduleViewMode.Month ? BuildMonthShell() : BuildTimeShell();
            Grid.SetRow(_content, 1);
            Root.Children.Add(_content);

            UpdateToolbarState();
        }
        finally
        {
            _isShellBuilding = false;
        }

        RequestDataUpdate();
    }

    private Grid BuildToolbar()
    {
        var grid = new Grid { Margin = new Thickness(12, 12, 12, 10), ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        grid.Children.Add(IconButton(Symbol.Back, "Previous", (_, _) => MoveSelectedDate(-1)));
        var today = TextButton("Today", (_, _) => SelectedDate = DateTimeOffset.Now);
        Grid.SetColumn(today, 1);
        grid.Children.Add(today);
        var next = IconButton(Symbol.Forward, "Next", (_, _) => MoveSelectedDate(1));
        Grid.SetColumn(next, 2);
        grid.Children.Add(next);

        _rangeTitle = new TextBlock
        {
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(_rangeTitle, 3);
        grid.Children.Add(_rangeTitle);

        return grid;
    }

    private FrameworkElement BuildTimeShell()
    {
        var days = GetVisibleDays().ToList();
        _timeScale = ScheduleLayoutCalculator.BuildTimeScale(_occurrences, days);
        _shell = new Grid
        {
            Margin = new Thickness(12, 0, 12, 12),
            BorderBrush = DividerBrush(),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8)
        };

        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Enabled,
            Padding = new Thickness(0, 0, 8, 0)
        };

        var surface = new Grid
        {
            MinHeight = _timeScale.TotalHeight,
            MinWidth = Math.Max(760, days.Count * MinDayWidth + GutterWidth)
        };
        surface.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        surface.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        surface.RowDefinitions.Add(new RowDefinition { MinHeight = _timeScale.TotalHeight });
        surface.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(GutterWidth) });
        foreach (var _ in days)
        {
            surface.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = MinDayWidth });
        }

        var corner = new Border { BorderBrush = DividerBrush(), BorderThickness = new Thickness(0, 0, 1, 1) };
        Grid.SetRow(corner, HeaderRow);
        surface.Children.Add(corner);
        for (var i = 0; i < days.Count; i++)
        {
            var header = BuildDayHeader(days[i]);
            Grid.SetRow(header, HeaderRow);
            Grid.SetColumn(header, i + 1);
            surface.Children.Add(header);
        }

        BuildTimedColumnCells(surface, days);
        BuildSpanLaneDividers(surface, days);

        _timeBody = surface;
        BuildTimeGutter(surface);
        BuildTimeGridLines(surface, days.Count);
        for (var i = 0; i < days.Count; i++)
        {
            var canvas = BuildDayCanvas(days[i]);
            Grid.SetRow(canvas, TimedRow);
            Grid.SetColumn(canvas, i + 1);
            Canvas.SetZIndex(canvas, 2);
            surface.Children.Add(canvas);
            _dayCanvases.Add(canvas);
        }

        scroll.Content = surface;
        _shell.Children.Add(scroll);
        return WrapWithEmptyState(_shell);
    }

    private FrameworkElement BuildMonthShell()
    {
        var days = GetVisibleDays();
        var grid = new Grid
        {
            Margin = new Thickness(12, 0, 12, 12),
            BorderBrush = DividerBrush(),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            MinWidth = 840,
            Width = 840
        };
        _monthGrid = grid;

        for (var i = 0; i < 7; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
        }

        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < 6; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition());
        }

        for (var i = 0; i < 7; i++)
        {
            var header = new TextBlock
            {
                Text = DayNames[i],
                Margin = new Thickness(10, 8, 10, 8),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            };
            Grid.SetColumn(header, i);
            grid.Children.Add(header);
        }

        for (var index = 0; index < 42; index++)
        {
            var day = days[index];
            var cell = BuildMonthCellShell(day, SelectedDate.Month);
            Grid.SetColumn(cell.Container, index % 7);
            Grid.SetRow(cell.Container, index / 7 + 1);
            grid.Children.Add(cell.Container);
            _monthCells.Add(cell);
        }

        var viewer = new ScrollViewer
        {
            Content = WrapWithEmptyState(grid),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        // A horizontal ScrollViewer measures with infinite width. Constrain the
        // month grid so long task titles cannot widen individual star columns.
        viewer.SizeChanged += (_, e) => grid.Width = Math.Max(840, e.NewSize.Width - 24);
        return viewer;
    }

    private Canvas BuildDayCanvas(DateOnly day)
    {
        var canvas = new Canvas
        {
            Background = new SolidColorBrush(Colors.Transparent),
            Height = _timeScale.TotalHeight,
            Tag = day.DayNumber
        };
        canvas.Clip = new RectangleGeometry { Rect = new Rect(0, 0, MinDayWidth, _timeScale.TotalHeight) };
        canvas.PointerPressed += DayCanvas_PointerPressed;
        canvas.SizeChanged += DayCanvas_SizeChanged;
        if (IsToday(day))
        {
            var nowLine = new Border
            {
                Tag = "NowLine",
                Height = 2,
                Background = AccentBrush(),
                IsHitTestVisible = false
            };
            Canvas.SetTop(nowLine, CurrentTimeTop());
            Canvas.SetLeft(nowLine, 0);
            canvas.Children.Add(nowLine);
        }

        return canvas;
    }

    private MonthCellVisual BuildMonthCellShell(DateOnly day, int visibleMonth)
    {
        var panel = new StackPanel { Padding = new Thickness(8), Spacing = 4 };
        var header = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(4, 0, 4, 0),
            Content = day.Day.ToString(),
            Tag = day.DayNumber
        };
        header.Click += EmptySlot_Click;
        panel.Children.Add(header);

        var overflow = new Button
        {
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Foreground = SecondaryBrush(),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            FontSize = 12,
            Visibility = Visibility.Collapsed
        };
        panel.Children.Add(overflow);

        var container = new Border
        {
            MinHeight = 112,
            BorderBrush = DividerBrush(),
            BorderThickness = IsToday(day) ? new Thickness(2) : new Thickness(0, 1, 1, 0),
            Background = IsToday(day)
                ? TodayTintBrush()
                : day.Month == visibleMonth ? null : new SolidColorBrush(Color.FromArgb(28, 120, 120, 120)),
            Child = panel
        };

        return new MonthCellVisual(day, container, panel, overflow);
    }

    private void UpdateOccurrenceLayer()
    {
        if (!IsLoaded || _content == null || _isShellBuilding || _isOccurrenceUpdateRunning)
        {
            return;
        }

        _isOccurrenceUpdateRunning = true;
        try
        {
            ClearEventVisuals();
            if (ViewMode == ScheduleViewMode.Month)
            {
                UpdateMonthOccurrences();
            }
            else
            {
                UpdateTimedOccurrences();
            }

            UpdateEmptyState();
        }
        finally
        {
            _isOccurrenceUpdateRunning = false;
        }
    }

    private void UpdateTimedOccurrences()
    {
        UpdateAllDayHeaders();
        _timedLayoutsByDay.Clear();
        _timeScale = ScheduleLayoutCalculator.BuildTimeScale(_occurrences, GetVisibleDays());
        UpdateTimeScaleShell();

        foreach (var canvas in _dayCanvases)
        {
            if (canvas.Tag is not int dayNumber)
            {
                continue;
            }

            canvas.Height = _timeScale.TotalHeight;
            var visuals = ScheduleLayoutCalculator.BuildTimedLayout(_occurrences, DateOnly.FromDayNumber(dayNumber), _timeScale);
            _timedLayoutsByDay[dayNumber] = visuals;
            foreach (var visual in visuals)
            {
                var card = GetEventCard();
                ConfigureEventCard(card, visual.Occurrence, compact: visual.Height < 38 || visual.IsPacked);
                Canvas.SetTop(card, GetCardTop(visual));
                card.Height = GetCardHeight(visual);
                Canvas.SetZIndex(card, 10 + (visual.IsPacked ? visual.StackRowCount + visual.StackRowIndex : visual.LaneCount + visual.Lane));
                DetachFromParent(card);
                canvas.Children.Add(card);
            }

            ArrangeTimedCards(canvas);
        }
    }

    private void UpdateAllDayHeaders()
    {
        UpdateAllDayRangeHeaders();

        foreach (var header in _dayHeaders)
        {
            var (dayStart, dayEnd) = ScheduleVisibleRange.For(header.Day, ScheduleViewMode.Day, TimeZoneInfo.Local);
            if (dayStart == dayEnd) continue;
            var allDay = _occurrences
                .Where(item => item.IsAllDay && item.IntersectsWindow(dayStart, dayEnd))
                .Where(item => !IsMultiDayWorkRange(item))
                .OrderBy(item => item.StartsAt)
                .ThenBy(item => item.Title)
                .ToList();

            foreach (var occurrence in allDay.Take(3))
            {
                var card = GetEventCard();
                ConfigureEventCard(card, occurrence, compact: true);
                DetachFromParent(card);
                header.Panel.Children.Add(card);
            }

            if (allDay.Count > 3)
            {
                header.Panel.Children.Add(BuildOverflowButton($"+{allDay.Count - 3} all-day", allDay.Skip(3)));
            }
        }
    }

    private void UpdateAllDayRangeHeaders()
    {
        if (_timeBody == null)
        {
            return;
        }

        var days = GetVisibleDays();
        if (days.Count == 0)
        {
            return;
        }

        var visibleStart = ScheduleVisibleRange.StartOfDay(days[0], TimeZoneInfo.Local);
        var visibleEnd = ScheduleVisibleRange.StartOfDay(days[^1].AddDays(1), TimeZoneInfo.Local);
        var rangeOccurrences = _occurrences
            .Where(IsMultiDayWorkRange)
            .Where(item => item.EndsAt > visibleStart && item.StartsAt < visibleEnd)
            .OrderBy(item => item.StartsAt)
            .ThenBy(item => item.EndsAt)
            .ThenBy(item => item.Title)
            .ToList();

        if (rangeOccurrences.Count == 0)
        {
            return;
        }

        var layouts = BuildRangeLayouts(rangeOccurrences, days[0], days.Count);
        var visibleRangeLanes = GetMaxVisibleRangeLanes();
        _visibleRangeLaneLimit = visibleRangeLanes;
        foreach (var layout in layouts.Where(item => item.Lane < visibleRangeLanes))
        {
            var card = GetEventCard();
            ConfigureEventCard(card, layout.Occurrence, compact: true);
            card.Height = SpanCardHeight;
            card.Margin = new Thickness(8, SpanLaneInset + (layout.Lane * (SpanCardHeight + SpanLaneGap)), 8, SpanLaneInset);
            card.HorizontalAlignment = HorizontalAlignment.Stretch;
            card.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetRow(card, SpanRow);
            Grid.SetColumn(card, layout.Start + 1);
            Grid.SetColumnSpan(card, Math.Max(1, layout.End - layout.Start));
            Canvas.SetZIndex(card, 5);
            DetachFromParent(card);
            _timeBody.Children.Add(card);
        }

        var hidden = layouts.Where(item => item.Lane >= visibleRangeLanes).Select(item => item.Occurrence).DistinctBy(item => item.Id).ToList();
        if (hidden.Count > 0)
        {
            var overflow = BuildOverflowButton($"+{hidden.Count} spans", hidden);
            overflow.Margin = new Thickness(8, SpanLaneInset + (visibleRangeLanes * (SpanCardHeight + SpanLaneGap)), 8, SpanLaneInset);
            overflow.HorizontalAlignment = HorizontalAlignment.Left;
            overflow.VerticalAlignment = VerticalAlignment.Top;
            overflow.Tag = SpanOverflowTag;
            Grid.SetRow(overflow, SpanRow);
            Grid.SetColumn(overflow, 1);
            Grid.SetColumnSpan(overflow, days.Count);
            Canvas.SetZIndex(overflow, 5);
            _timeBody.Children.Add(overflow);
        }
    }

    private void UpdateMonthOccurrences()
    {
        var visibleLanes = GetMaxVisibleRangeLanes();
        _visibleRangeLaneLimit = visibleLanes;
        var weeks = UpdateMonthRangeOccurrences(visibleLanes);
        if (weeks.Count != 6) return;

        for (var index = 0; index < _monthCells.Count; index++)
        {
            var cell = _monthCells[index];
            var ranges = weeks[index / 7];
            var reserved = ranges.Where(item => item.Lane < visibleLanes)
                .Select(item => item.Lane + 1).DefaultIfEmpty(0).Max();
            if (reserved > 0)
                cell.Panel.Children.Insert(1, new Border { Height = reserved * (SpanCardHeight + SpanLaneGap), IsHitTestVisible = false });
            var (dayStart, dayEnd) = ScheduleVisibleRange.For(cell.Day, ScheduleViewMode.Day, TimeZoneInfo.Local);
            if (cell.Panel.Children[0] is Button dateButton) dateButton.IsEnabled = dayStart < dayEnd;
            if (dayStart == dayEnd) continue;
            var dayOccurrences = _occurrences
                .Where(item => item.IntersectsWindow(dayStart, dayEnd))
                .Where(item => !IsMultiDayWorkRange(item))
                .OrderBy(item => item.IsAllDay ? 0 : 1)
                .ThenBy(item => item.StartsAt)
                .ToList();

            foreach (var occurrence in dayOccurrences.Take(3))
            {
                var card = GetEventCard();
                ConfigureEventCard(card, occurrence, compact: true);
                DetachFromParent(card);
                cell.Panel.Children.Insert(cell.Panel.Children.Count - 1, card);
            }

            var hidden = ranges.Where(item => item.Lane >= visibleLanes && item.Start <= index % 7 && item.End > index % 7)
                .Select(item => item.Occurrence).Concat(dayOccurrences.Skip(3)).DistinctBy(item => item.Id).ToList();
            if (hidden.Count > 0)
            {
                cell.OverflowButton.Content = $"+{hidden.Count} more";
                cell.OverflowButton.Visibility = Visibility.Visible;
                AttachOverflowFlyout(cell.OverflowButton, hidden);
            }
        }
    }

    private IReadOnlyList<IReadOnlyList<RangeLayout>> UpdateMonthRangeOccurrences(int visibleLanes)
    {
        var weeks = new List<IReadOnlyList<RangeLayout>>();
        if (_monthGrid == null || _monthCells.Count == 0)
        {
            return weeks;
        }

        for (var weekIndex = 0; weekIndex < 6; weekIndex++)
        {
            var layouts = BuildRangeLayouts(_occurrences, _monthCells[weekIndex * 7].Day, 7);
            weeks.Add(layouts);
            foreach (var layout in layouts.Where(item => item.Lane < visibleLanes))
            {
                var card = GetEventCard();
                ConfigureEventCard(card, layout.Occurrence, compact: true);
                card.Height = SpanCardHeight;
                card.Margin = new Thickness(8, 34 + (layout.Lane * (SpanCardHeight + SpanLaneGap)), 8, 4);
                card.HorizontalAlignment = HorizontalAlignment.Stretch;
                card.VerticalAlignment = VerticalAlignment.Top;
                Grid.SetRow(card, weekIndex + 1);
                Grid.SetColumn(card, layout.Start);
                Grid.SetColumnSpan(card, layout.End - layout.Start);
                Canvas.SetZIndex(card, 5);
                DetachFromParent(card);
                _monthGrid.Children.Add(card);
            }
        }
        return weeks;
    }

    private void ClearEventVisuals()
    {
        _timedLayoutsByDay.Clear();
        ClearTimedEventCards();
        ClearAllDayHeaderEventCards();
        ClearMonthEventCards();
    }

    private void ClearTimedEventCards()
    {
        foreach (var canvas in _dayCanvases)
        {
            for (var i = canvas.Children.Count - 1; i >= 0; i--)
            {
                if (canvas.Children[i] is Button { Tag: ScheduleOccurrenceDto } button)
                {
                    canvas.Children.RemoveAt(i);
                    RecycleEventCard(button);
                }
            }
        }
    }

    private void ClearAllDayHeaderEventCards()
    {
        ClearAllDayRangeEventCards();
        foreach (var header in _dayHeaders)
        {
            RemoveDynamicHeaderChildren(header.Panel);
        }
    }

    private void ClearAllDayRangeEventCards()
    {
        if (_timeBody == null)
        {
            return;
        }

        for (var i = _timeBody.Children.Count - 1; i >= 0; i--)
        {
            if (_timeBody.Children[i] is Button { Tag: ScheduleOccurrenceDto occurrence } button
                && IsMultiDayWorkRange(occurrence)
                && Grid.GetRow(button) == SpanRow)
            {
                _timeBody.Children.RemoveAt(i);
                RecycleEventCard(button);
            }
            else if (_timeBody.Children[i] is Button { Tag: string tag } overflow
                && tag == SpanOverflowTag
                && Grid.GetRow(overflow) == SpanRow)
            {
                overflow.Flyout = null;
                _timeBody.Children.RemoveAt(i);
            }
        }
    }

    private void ClearMonthEventCards()
    {
        if (_monthGrid != null)
        {
            for (var i = _monthGrid.Children.Count - 1; i >= 0; i--)
            {
                if (_monthGrid.Children[i] is Button { Tag: ScheduleOccurrenceDto occurrence } button
                    && IsMultiDayWorkRange(occurrence))
                {
                    _monthGrid.Children.RemoveAt(i);
                    RecycleEventCard(button);
                }
            }
        }

        foreach (var cell in _monthCells)
        {
            for (var i = cell.Panel.Children.Count - 1; i >= 1; i--)
            {
                if (ReferenceEquals(cell.Panel.Children[i], cell.OverflowButton))
                {
                    cell.OverflowButton.Visibility = Visibility.Collapsed;
                    cell.OverflowButton.Content = string.Empty;
                    cell.OverflowButton.Flyout = null;
                    continue;
                }

                if (cell.Panel.Children[i] is Button button)
                {
                    cell.Panel.Children.RemoveAt(i);
                    RecycleEventCard(button);
                }
                else
                {
                    cell.Panel.Children.RemoveAt(i);
                }
            }
        }
    }

    private void RemoveDynamicHeaderChildren(Panel panel)
    {
        for (var i = panel.Children.Count - 1; i >= 1; i--)
        {
            if (panel.Children[i] is Button button)
            {
                panel.Children.RemoveAt(i);
                RecycleEventCard(button);
            }
            else
            {
                panel.Children.RemoveAt(i);
            }
        }
    }

    private Button GetEventCard()
    {
        if (_eventCardPool.Count > 0)
        {
            var index = _eventCardPool.Count - 1;
            var button = _eventCardPool[index];
            _eventCardPool.RemoveAt(index);
            DetachFromParent(button);
            Debug.Assert(button.Parent == null, "Scheduler event card must be detached before reuse.");
            button.Tapped -= Occurrence_Tapped;
            button.Tapped += Occurrence_Tapped;
            button.IsEnabled = true;
            return button;
        }

        var card = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(5),
            IsEnabled = true
        };
        card.Tapped += Occurrence_Tapped;
        return card;
    }

    private void RecycleEventCard(Button button)
    {
        DetachFromParent(button);
        button.Tag = null;
        button.Content = null;
        button.Command = null;
        button.CommandParameter = null;
        button.IsEnabled = true;
        button.Width = double.NaN;
        button.Height = double.NaN;
        button.MinHeight = 0;
        ToolTipService.SetToolTip(button, null);
        if (!_eventCardPool.Contains(button))
        {
            _eventCardPool.Add(button);
        }
    }

    private static void DetachFromParent(FrameworkElement element)
    {
        if (element.Parent is Panel panel)
        {
            panel.Children.Remove(element);
        }
    }

    private Button BuildOverflowButton(string text, IEnumerable<ScheduleOccurrenceDto> occurrences)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Foreground = SecondaryBrush(),
            FontSize = 12
        };
        AttachOverflowFlyout(button, occurrences);
        return button;
    }

    private void AttachOverflowFlyout(Button button, IEnumerable<ScheduleOccurrenceDto> occurrences)
    {
        var panel = new StackPanel
        {
            MinWidth = 260,
            MaxWidth = 360,
            Padding = new Thickness(8),
            Spacing = 4
        };
        var flyout = new Flyout
        {
            Content = new ScrollViewer
            {
                Content = panel, MaxHeight = 360,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            }
        };

        foreach (var occurrence in occurrences)
        {
            var item = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 5, 8, 5),
                Background = new SolidColorBrush(PriorityColor(occurrence)),
                Foreground = new SolidColorBrush(Colors.White),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(5),
                Tag = occurrence,
                Content = new TextBlock
                {
                    Text = $"{ScheduleOccurrenceLabel.Create(occurrence, TimeZoneInfo.Local).Text}  {DisplayTitle(occurrence)}",
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = 1
                }
            };
            item.Click += (sender, _) =>
            {
                flyout.Hide();
                InvokeOccurrence(sender);
            };
            panel.Children.Add(item);
        }

        button.Flyout = flyout;
    }

    private void ConfigureEventCard(Button button, ScheduleOccurrenceDto occurrence, bool compact)
    {
        var label = ScheduleOccurrenceLabel.Create(occurrence, TimeZoneInfo.Local);
        var stackTitle = label.IncludesDates || IsMultiDayWorkRange(occurrence);
        button.Width = double.NaN;
        button.Height = double.NaN;
        button.Margin = new Thickness(0);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.VerticalAlignment = VerticalAlignment.Top;
        button.Padding = stackTitle
            ? new Thickness(8, 4, 8, 4)
            : compact ? new Thickness(6, 2, 6, 2) : new Thickness(8, 5, 8, 5);
        button.MinHeight = stackTitle ? SpanCardHeight : compact ? 22 : 30;
        button.Background = new SolidColorBrush(PriorityColor(occurrence));
        button.Foreground = new SolidColorBrush(Colors.White);
        button.Tag = occurrence;
        button.Command = null;
        button.CommandParameter = null;
        button.IsEnabled = true;
        var title = DisplayTitle(occurrence);
        var timeLabel = label.Text;
        var visibleTimeLabel = occurrence.IsRecurring ? $"{timeLabel}  Repeats" : timeLabel;
        ToolTipService.SetToolTip(button, $"{timeLabel}  {title}{BuildScheduleDetail(occurrence)}");

        if (stackTitle)
        {
            button.Content = new StackPanel
            {
                Spacing = 0,
                Children =
                {
                    new TextBlock
                    {
                        Text = visibleTimeLabel,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        FontSize = 10,
                        Opacity = 0.92,
                        MaxLines = 1
                    },
                    new TextBlock
                    {
                        Text = title,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        FontSize = 11,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        MaxLines = 1
                    }
                }
            };
            return;
        }

        if (compact)
        {
            button.Content = new TextBlock
            {
                Text = $"{visibleTimeLabel}  {title}",
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                MaxLines = 1
            };
            return;
        }

        button.Content = new StackPanel
        {
            Spacing = 1,
            Children =
            {
                new TextBlock
                {
                    Text = visibleTimeLabel,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    FontSize = 11,
                    Opacity = 0.92,
                    MaxLines = 1
                },
                new TextBlock
                {
                    Text = title,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    MaxLines = 1
                }
            }
        };
    }

    private void DayCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is Canvas canvas && IsLoaded && !_isShellBuilding)
        {
            UpdateDayCanvasClip(canvas);
            RequestArrangeTimedCards(canvas);
        }
    }

    private void UpdateDayCanvasClip(Canvas canvas)
    {
        canvas.Clip = new RectangleGeometry
        {
            Rect = new Rect(0, 0, Math.Max(0, canvas.ActualWidth), Math.Max(0, canvas.ActualHeight))
        };
    }

    private void RequestArrangeTimedCards(Canvas canvas)
    {
        if (!_arrangeQueuedCanvases.Add(canvas))
        {
            return;
        }

        DispatcherQueue.TryEnqueueObserved(DispatcherQueuePriority.Low, () =>
        {
            _arrangeQueuedCanvases.Remove(canvas);
            if (!IsLoaded || _isShellBuilding)
            {
                return;
            }

            ArrangeTimedCards(canvas);
        });
    }

    private void ArrangeTimedCards(Canvas canvas)
    {
        if (canvas.Tag is not int dayNumber || canvas.ActualWidth <= 0)
        {
            return;
        }

        if (!_timedLayoutsByDay.TryGetValue(dayNumber, out var visuals))
        {
            visuals = ScheduleLayoutCalculator.BuildTimedLayout(_occurrences, DateOnly.FromDayNumber(dayNumber), _timeScale);
            _timedLayoutsByDay[dayNumber] = visuals;
        }

        UpdateNowLine(canvas);
        var cards = canvas.Children.OfType<Button>().ToList();
        var count = Math.Min(visuals.Count, cards.Count);
        for (var i = 0; i < count; i++)
        {
            var card = cards[i];
            var visual = visuals[i];
            var isPacked = visual.IsPacked;
            var left = isPacked
                ? TimedCardHorizontalInset
                : (canvas.ActualWidth * visual.LeftPercent) + TimedCardHorizontalInset;
            var width = isPacked
                ? canvas.ActualWidth - (TimedCardHorizontalInset * 2)
                : (canvas.ActualWidth * visual.WidthPercent) - (TimedCardHorizontalInset * 2);
            card.Width = Math.Max(0, width);
            card.Height = GetCardHeight(visual);
            Canvas.SetTop(card, GetCardTop(visual));
            Canvas.SetLeft(card, Math.Max(0, left));
        }
    }

    private static double GetCardTop(ScheduleVisualOccurrence visual) =>
        visual.DisplayTop;

    private static double GetCardHeight(ScheduleVisualOccurrence visual) =>
        visual.DisplayHeight;

    private void UpdateNowLine(Canvas canvas)
    {
        foreach (var border in canvas.Children.OfType<Border>())
        {
            if (border.Tag as string == "NowLine")
            {
                border.Width = canvas.ActualWidth;
                Canvas.SetTop(border, CurrentTimeTop());
                break;
            }
        }
    }

    private double CurrentTimeTop()
    {
        var now = DateTimeOffset.Now;
        return ScheduleLayoutCalculator.MapMinuteToTop(_timeScale, (now.Hour * 60d) + now.Minute);
    }

    private FrameworkElement BuildDayHeader(DateOnly day)
    {
        var panel = new StackPanel { Margin = new Thickness(8), Spacing = 4 };
        panel.Children.Add(new TextBlock
        {
            Text = $"{day:ddd} {day.Day}",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        _dayHeaders.Add(new DayHeaderVisual(day, panel));

        return new Border
        {
            BorderBrush = DividerBrush(),
            BorderThickness = new Thickness(0, 0, 1, 1),
            Background = IsToday(day) ? TodayTintBrush() : null,
            Child = panel
        };
    }

    private void BuildTimeGutter(Grid body)
    {
        var canvas = new Canvas { Height = _timeScale.TotalHeight };
        _timeGutter = canvas;
        foreach (var tick in _timeScale.Ticks)
        {
            var label = new TextBlock
            {
                Text = tick.Label,
                FontSize = tick.IsMinor ? 11 : 12,
                FontWeight = tick.IsMinor ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = tick.IsMinor ? AccentBrush() : SecondaryBrush()
            };
            Canvas.SetTop(label, tick.Top + 4);
            Canvas.SetLeft(label, 4);
            canvas.Children.Add(label);
        }

        Grid.SetRow(canvas, TimedRow);
        body.Children.Add(canvas);
    }

    private void BuildTimedColumnCells(Grid body, IReadOnlyList<DateOnly> days)
    {
        var gutter = new Border
        {
            BorderBrush = DividerBrush(),
            BorderThickness = new Thickness(0, 0, 1, 0),
            IsHitTestVisible = false
        };
        Grid.SetRow(gutter, TimedRow);
        Canvas.SetZIndex(gutter, 0);
        body.Children.Add(gutter);

        for (var index = 0; index < days.Count; index++)
        {
            var day = days[index];
            var cell = new Border
            {
                Background = IsToday(day) ? TodayTintBrush() : new SolidColorBrush(Colors.Transparent),
                BorderBrush = DividerBrush(),
                BorderThickness = new Thickness(0, 0, 1, 0),
                IsHitTestVisible = false
            };
            Grid.SetColumn(cell, index + 1);
            Grid.SetRow(cell, TimedRow);
            Canvas.SetZIndex(cell, 0);
            body.Children.Add(cell);
        }
    }

    private void BuildSpanLaneDividers(Grid body, IReadOnlyList<DateOnly> days)
    {
        var gutter = new Border
        {
            BorderBrush = DividerBrush(),
            BorderThickness = new Thickness(0, 0, 1, 1),
            IsHitTestVisible = false
        };
        Grid.SetRow(gutter, SpanRow);
        Canvas.SetZIndex(gutter, 0);
        body.Children.Add(gutter);

        for (var column = 1; column <= days.Count; column++)
        {
            var day = days[column - 1];
            var line = new Border
            {
                Background = IsToday(day) ? TodayTintBrush() : new SolidColorBrush(Colors.Transparent),
                BorderBrush = DividerBrush(),
                BorderThickness = new Thickness(0, 0, 1, 1),
                IsHitTestVisible = false
            };
            Grid.SetColumn(line, column);
            Grid.SetRow(line, SpanRow);
            Canvas.SetZIndex(line, 0);
            body.Children.Add(line);
        }
    }

    private void BuildTimeGridLines(Grid body, int dayCount)
    {
        var grid = new Grid
        {
            Height = _timeScale.TotalHeight,
            IsHitTestVisible = false
        };
        _timeGridLines = grid;

        for (var index = 0; index < _timeScale.Segments.Count; index++)
        {
            var segment = _timeScale.Segments[index];
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(segment.Height) });
            var line = new Border
            {
                BorderBrush = DividerBrush(),
                BorderThickness = new Thickness(0, index == 0 ? 0 : 1, 0, 0)
            };
            Grid.SetRow(line, index);
            Grid.SetColumnSpan(line, dayCount + 1);
            grid.Children.Add(line);
        }

        Grid.SetColumnSpan(grid, dayCount + 1);
        Grid.SetRow(grid, TimedRow);
        Canvas.SetZIndex(grid, 1);
        body.Children.Insert(0, grid);
    }

    private void UpdateTimeScaleShell()
    {
        if (_timeBody == null)
        {
            return;
        }

        _timeBody.MinHeight = _timeScale.TotalHeight;
        if (_timeBody.RowDefinitions.Count > TimedRow)
        {
            _timeBody.RowDefinitions[TimedRow].MinHeight = _timeScale.TotalHeight;
        }
        foreach (var canvas in _dayCanvases)
        {
            canvas.Height = _timeScale.TotalHeight;
            UpdateDayCanvasClip(canvas);
        }

        if (_timeGridLines != null)
        {
            _timeBody.Children.Remove(_timeGridLines);
            _timeGridLines = null;
        }

        if (_timeGutter != null)
        {
            _timeBody.Children.Remove(_timeGutter);
            _timeGutter = null;
        }

        BuildTimeGridLines(_timeBody, _dayCanvases.Count);
        BuildTimeGutter(_timeBody);
    }

    private FrameworkElement WrapWithEmptyState(FrameworkElement content)
    {
        var grid = new Grid();
        grid.Children.Add(content);
        grid.Children.Add(new Border
        {
            Name = "EmptyState",
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Padding = new Thickness(18, 10, 18, 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = EmptyStateBrush(),
            BorderBrush = DividerBrush(),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = new TextBlock
            {
                Text = EmptyText,
                Foreground = PrimaryTextBrush(),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            }
        });
        return grid;
    }

    private void UpdateEmptyState()
    {
        SetEmptyStateVisibility(_content);
    }

    private void SetEmptyStateVisibility(DependencyObject? parent)
    {
        if (parent == null)
        {
            return;
        }

        var childCount = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < childCount; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is Border { Name: "EmptyState" } empty)
            {
                empty.Visibility = _occurrences.Count == 0 && !IsLoading && IsResultComplete
                    ? Visibility.Visible : Visibility.Collapsed;
                empty.IsHitTestVisible = false;
                if (empty.Child is TextBlock text)
                {
                    text.Text = EmptyText;
                }
            }

            SetEmptyStateVisibility(child);
        }
    }

    private Button TextButton(string text, RoutedEventHandler click)
    {
        var button = new Button { Content = text };
        button.Click += click;
        return button;
    }

    private Button IconButton(Symbol symbol, string tooltip, RoutedEventHandler click)
    {
        var button = new Button { Content = new SymbolIcon(symbol) };
        ToolTipService.SetToolTip(button, tooltip);
        button.Click += click;
        return button;
    }

    private void MoveSelectedDate(int direction)
    {
        SelectedDate = ViewMode switch
        {
            ScheduleViewMode.Day => SelectedDate.AddDays(direction),
            ScheduleViewMode.Month => SelectedDate.AddMonths(direction),
            _ => SelectedDate.AddDays(direction * 7)
        };
    }

    private void Occurrence_Tapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        InvokeOccurrence(sender);
    }

    private void InvokeOccurrence(object sender)
    {
        if (sender is Button { Tag: ScheduleOccurrenceDto occurrence }
            && OccurrenceInvokedCommand?.CanExecute(occurrence) == true)
        {
            OccurrenceInvokedCommand.Execute(occurrence);
        }
    }

    private void EmptySlot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int dayNumber }) return;
        var date = DateOnly.FromDayNumber(dayNumber);
        var slot = ScheduleVisibleRange.StartOfDay(date, TimeZoneInfo.Local);
        if (DateOnly.FromDateTime(slot.Date) != date) return;
        if (EmptySlotInvokedCommand?.CanExecute(slot) == true)
        {
            EmptySlotInvokedCommand.Execute(slot);
        }
    }

    private void DayCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Canvas { Tag: int dayNumber })
        {
            return;
        }

        if (IsInsideOccurrenceCard(e.OriginalSource as DependencyObject))
        {
            return;
        }

        var position = e.GetCurrentPoint((UIElement)sender).Position;
        var totalMinutes = ScheduleLayoutCalculator.MapTopToMinute(_timeScale, position.Y);
        var snappedMinutes = (int)(Math.Floor(totalMinutes / 30d) * 30d);
        var civil = DateOnly.FromDayNumber(dayNumber).ToDateTime(TimeOnly.MinValue).AddMinutes(snappedMinutes);
        if (!TaskDatePresentation.TryResolveLocalTime(civil, TimeZoneInfo.Local, out var slot, out var error))
        {
            new Flyout { Content = new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap, MaxWidth = 280 } }
                .ShowAt((FrameworkElement)sender);
            e.Handled = true;
            return;
        }
        if (EmptySlotInvokedCommand?.CanExecute(slot) == true)
        {
            EmptySlotInvokedCommand.Execute(slot);
            e.Handled = true;
        }
    }

    private static bool IsInsideOccurrenceCard(DependencyObject? source)
    {
        var current = source;
        while (current != null)
        {
            if (current is Button { Tag: ScheduleOccurrenceDto })
            {
                return true;
            }

            current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private void RefreshOccurrenceSnapshot()
    {
        _occurrences = ItemsSource?.Cast<object>().OfType<ScheduleOccurrenceDto>().ToList() ?? [];
    }

    private void UpdateToolbarState()
    {
        if (_rangeTitle != null)
        {
            _rangeTitle.Text = BuildRangeTitle();
        }

    }

    private IReadOnlyList<DateOnly> GetVisibleDays()
    {
        return ScheduleVisibleRange.Days(DateOnly.FromDateTime(SelectedDate.Date), ViewMode);
    }

    private string BuildRangeTitle()
    {
        var days = GetVisibleDays();
        if (ViewMode == ScheduleViewMode.Day)
        {
            return SelectedDate.ToString("dddd, MMM d, yyyy");
        }

        if (ViewMode == ScheduleViewMode.Month)
        {
            return SelectedDate.ToString("MMMM yyyy");
        }

        return $"{days.First():MMM d} - {days.Last():MMM d, yyyy}";
    }

    private static string BuildScheduleDetail(ScheduleOccurrenceDto occurrence)
    {
        var parts = new List<string>
        {
            $"Shown as {OccurrenceKindText(occurrence.Kind)}"
        };
        if (occurrence.TaskStartAt is { } startAt)
        {
            parts.Add($"Start {startAt:g}");
        }

        if (occurrence.TaskDueAt is { } dueAt)
        {
            parts.Add($"Due {dueAt:g}");
        }

        if (occurrence.TaskEndAt is { } endAt)
        {
            parts.Add($"End {endAt:g}");
        }

        if (occurrence.IsCompleted)
        {
            parts.Add("Completed");
        }

        if (occurrence.IsRecurring)
        {
            parts.Add($"Repeats {FormatRecurrence(occurrence)}");
        }

        return parts.Count == 0 ? string.Empty : $"  ({string.Join("; ", parts)})";
    }

    private static string FormatRecurrence(ScheduleOccurrenceDto occurrence)
    {
        var kind = !string.IsNullOrWhiteSpace(occurrence.RecurrenceKind) && occurrence.RecurrenceKind != "None"
            ? occurrence.RecurrenceKind.ToLowerInvariant()
            : "regularly";
        return occurrence.RecurrenceInterval > 1
            ? $"every {occurrence.RecurrenceInterval} {kind}"
            : kind;
    }

    private static bool IsMultiDayWorkRange(ScheduleOccurrenceDto occurrence) =>
        ScheduleSpanLayout.IsMultiDay(occurrence, TimeZoneInfo.Local);

    private static IReadOnlyList<RangeLayout> BuildRangeLayouts(
        IReadOnlyList<ScheduleOccurrenceDto> occurrences,
        DateOnly visibleStart,
        int dayCount)
    {
        return ScheduleSpanLayout.Build(occurrences, visibleStart, dayCount, TimeZoneInfo.Local)
            .Select(item => new RangeLayout(item.Occurrence, item.Start, item.End, item.Lane)).ToList();
    }

    private int GetMaxVisibleRangeLanes()
    {
        var width = ActualWidth > 0 ? ActualWidth : _timeBody?.ActualWidth ?? 0;
        var height = ActualHeight > 0 ? ActualHeight : _timeBody?.ActualHeight ?? 0;
        if ((width > 0 && width < CompactRangeLaneWidth) || (height > 0 && height < CompactRangeLaneHeight))
        {
            return CompactVisibleRangeLanes;
        }

        return MaxVisibleRangeLanes;
    }

    private static string OccurrenceKindText(ScheduleOccurrenceKind kind) =>
        kind switch
        {
            ScheduleOccurrenceKind.Start => "Start",
            ScheduleOccurrenceKind.WorkBlock => "Work",
            _ => "Due"
        };

    private static string DisplayTitle(ScheduleOccurrenceDto occurrence) =>
        string.IsNullOrWhiteSpace(occurrence.Title) ? "Untitled task" : occurrence.Title;

    private Brush DividerBrush() => SchedulerThemeBrushes.GetDivider(Root);
    private Brush SecondaryBrush() => SchedulerThemeBrushes.GetSecondary(Root);
    private Brush PrimaryTextBrush() => SchedulerThemeBrushes.GetPrimary(Root);
    private Brush EmptyStateBrush() => SchedulerThemeBrushes.GetEmptyState(Root);
    private Brush TodayTintBrush() => SchedulerThemeBrushes.GetToday(Root);
    private Brush AccentBrush() => SchedulerThemeBrushes.GetAccent(Root);

    private bool IsToday(DateOnly value) => value.DayNumber == TodayDayNumber;

    private static Color PriorityColor(ScheduleOccurrenceDto occurrence)
    {
        var priority = occurrence.Priority ?? occurrence.ColorKey;
        return priority?.Trim().ToLowerInvariant() switch
        {
            "critical" => Color.FromArgb(255, 220, 38, 38),
            "high" => Color.FromArgb(255, 234, 88, 12),
            "medium" => Color.FromArgb(255, 59, 130, 246),
            "low" => Color.FromArgb(255, 16, 185, 129),
            _ => Color.FromArgb(255, 124, 58, 237)
        };
    }

    private sealed record MonthCellVisual(
        DateOnly Day,
        Border Container,
        StackPanel Panel,
        Button OverflowButton);

    private sealed record RangeLayout(ScheduleOccurrenceDto Occurrence, int Start, int End, int Lane);

    private sealed record DayHeaderVisual(DateOnly Day, StackPanel Panel);
}
