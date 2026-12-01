using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PredatorLite.App.ViewModels;
using PredatorLite.Core.Models;
using PredatorLite.Core.Services;
using Windows.Foundation;

namespace PredatorLite.App.Views;

public sealed partial class CoolingPage : Page
{
    private const double MinChartTemperature = FanCurveEngine.MinimumTemperatureC;
    private const double MaxChartTemperature = FanCurveEngine.SafetyTemperatureC;
    private const double MinChartSpeed = 20d;
    private const double MaxChartSpeed = FanCurveEngine.SafetySpeedPercent;
    private static readonly int[] SpeedGridTicks = [20, 40, 60, 80, 100];
    private static readonly int[] TemperatureGridTicks = [20, 35, 50, 65, 80, 95];

    private readonly List<FanCurvePointViewModel> _subscribedPoints = [];
    private readonly List<FanCurvePoint> _cachedCurveModelPoints = [];
    private bool _isSubscribed;
    private bool _bindingsPaused;
    private bool _chartBuilt;
    private double _plotLeft;
    private double _plotTop;
    private double _plotBottom;
    private double _plotWidth;
    private double _plotHeight;
    private Line? _liveLine;
    private Ellipse? _liveHalo;
    private Ellipse? _liveDot;

    public CoolingPage(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        CurveSelector.SelectedItem = ViewModel.SelectedFanCurveChannel == FanCurveChannel.Gpu
            ? GpuCurveSelector
            : CpuCurveSelector;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += OnActualThemeChanged;
    }

    public MainViewModel ViewModel { get; }

#pragma warning disable CA1822 // WinUI x:Bind emits instance access for these one-time values.
    public FanMode AutoFanMode => FanMode.Auto;

    public FanMode MaxFanMode => FanMode.Max;

    public FanCurveChannel CpuFanCurveChannel => FanCurveChannel.Cpu;

    public FanCurveChannel GpuFanCurveChannel => FanCurveChannel.Gpu;
#pragma warning restore CA1822

    public static Visibility ChannelVisibility(
        FanCurveChannel selectedChannel,
        FanCurveChannel expectedChannel) =>
        selectedChannel == expectedChannel ? Visibility.Visible : Visibility.Collapsed;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_bindingsPaused)
        {
            _bindingsPaused = false;
            Bindings.Update();
        }

        SubscribeToCurveUpdates();
        RebuildCurveChart();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        UnsubscribeFromCurveUpdates();
        Bindings.StopTracking();
        _bindingsPaused = true;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (!_isSubscribed)
        {
            return;
        }

        Bindings.Update();
        RebuildCurveChart();
    }

    private void CurveSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        FanCurveChannel selectedChannel =
            ReferenceEquals(sender.SelectedItem, GpuCurveSelector)
                ? FanCurveChannel.Gpu
                : FanCurveChannel.Cpu;
        if (ViewModel.SelectedFanCurveChannel != selectedChannel)
        {
            ViewModel.SelectedFanCurveChannel = selectedChannel;
            if (!_isSubscribed)
            {
                RebuildCurveChart();
            }
        }
        else
        {
            RebuildCurveChart();
        }
    }

    private void CurveChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RebuildCurveChart();

    private void SubscribeToCurveUpdates()
    {
        if (_isSubscribed)
        {
            return;
        }

        _isSubscribed = true;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.CpuFanPoints.CollectionChanged += OnCurveCollectionChanged;
        ViewModel.GpuFanPoints.CollectionChanged += OnCurveCollectionChanged;
        RebindPointSubscriptions();
    }

    private void UnsubscribeFromCurveUpdates()
    {
        if (!_isSubscribed)
        {
            return;
        }

        _isSubscribed = false;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.CpuFanPoints.CollectionChanged -= OnCurveCollectionChanged;
        ViewModel.GpuFanPoints.CollectionChanged -= OnCurveCollectionChanged;
        ClearPointSubscriptions();
    }

    private void RebindPointSubscriptions()
    {
        ClearPointSubscriptions();
        foreach (FanCurvePointViewModel point in ViewModel.CpuFanPoints)
        {
            point.PropertyChanged += OnCurvePointPropertyChanged;
            _subscribedPoints.Add(point);
        }

        foreach (FanCurvePointViewModel point in ViewModel.GpuFanPoints)
        {
            point.PropertyChanged += OnCurvePointPropertyChanged;
            _subscribedPoints.Add(point);
        }
    }

    private void ClearPointSubscriptions()
    {
        foreach (FanCurvePointViewModel point in _subscribedPoints)
        {
            point.PropertyChanged -= OnCurvePointPropertyChanged;
        }

        _subscribedPoints.Clear();
    }

    private void OnCurveCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebindPointSubscriptions();
        RebuildCurveChart();
    }

    private void OnCurvePointPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is FanCurvePointViewModel point && point.Channel != ViewModel.SelectedFanCurveChannel)
        {
            return;
        }

        if (e.PropertyName is nameof(FanCurvePointViewModel.TemperatureC) or
            nameof(FanCurvePointViewModel.SpeedPercent) or
            nameof(FanCurvePointViewModel.HasValidationIssue))
        {
            RebuildCurveChart();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.SelectedFanCurveChannel) or
            nameof(MainViewModel.IsFanCurveValid))
        {
            RebuildCurveChart();
            return;
        }

        if ((e.PropertyName == nameof(MainViewModel.CpuTemperatureValue) &&
                ViewModel.SelectedFanCurveChannel == FanCurveChannel.Cpu) ||
            (e.PropertyName == nameof(MainViewModel.GpuTemperatureValue) &&
                ViewModel.SelectedFanCurveChannel == FanCurveChannel.Gpu))
        {
            UpdateLiveMarker();
        }
    }

    private double MapX(double temperatureC)
    {
        double clamped = Math.Clamp(temperatureC, MinChartTemperature, MaxChartTemperature);
        double ratio = (clamped - MinChartTemperature) / (MaxChartTemperature - MinChartTemperature);
        return _plotLeft + (ratio * _plotWidth);
    }

    private double MapY(double speedPercent)
    {
        double clamped = Math.Clamp(speedPercent, MinChartSpeed, MaxChartSpeed);
        double ratio = (clamped - MinChartSpeed) / (MaxChartSpeed - MinChartSpeed);
        return _plotBottom - (ratio * _plotHeight);
    }

    private void RebuildCurveChart()
    {
        double width = CurveChartCanvas.ActualWidth;
        double height = CurveChartCanvas.ActualHeight;
        CurveChartCanvas.Children.Clear();
        _chartBuilt = false;
        _liveLine = null;
        _liveHalo = null;
        _liveDot = null;
        _cachedCurveModelPoints.Clear();

        if (width < 80d || height < 60d)
        {
            return;
        }

        const double plotLeft = 36d;
        const double plotTop = 10d;
        const double plotRightMargin = 14d;
        const double plotBottomMargin = 22d;
        double plotRight = width - plotRightMargin;
        double plotBottom = height - plotBottomMargin;
        double plotWidth = plotRight - plotLeft;
        double plotHeight = plotBottom - plotTop;
        if (plotWidth <= 20d || plotHeight <= 20d)
        {
            return;
        }

        Brush? gridBrush = ChartBrushGrid.Background;
        Brush? axisBrush = ChartBrushAxis.Background;
        Brush? curveBrush = ChartBrushCurve.Background;
        Brush? fillBrush = ChartBrushFill.Background;
        Brush? safetyBrush = ChartBrushSafety.Background;
        Brush? liveBrush = ChartBrushLive.Background;
        Brush? nodeFillBrush = ChartBrushNodeFill.Background;
        Brush? criticalBrush = ChartBrushCritical.Background;
        if (gridBrush is null ||
            axisBrush is null ||
            curveBrush is null ||
            fillBrush is null ||
            safetyBrush is null ||
            liveBrush is null ||
            nodeFillBrush is null ||
            criticalBrush is null)
        {
            return;
        }

        _plotLeft = plotLeft;
        _plotTop = plotTop;
        _plotBottom = plotBottom;
        _plotWidth = plotWidth;
        _plotHeight = plotHeight;

        // Horizontal speed grid lines & Y-axis labels
        foreach (int speedTick in SpeedGridTicks)
        {
            double y = MapY(speedTick);
            CurveChartCanvas.Children.Add(new Line
            {
                X1 = plotLeft,
                X2 = plotRight,
                Y1 = y,
                Y2 = y,
                Stroke = gridBrush,
                StrokeThickness = 1d
            });

            TextBlock label = new()
            {
                Width = plotLeft - 6d,
                FontSize = 10d,
                Foreground = axisBrush,
                Text = string.Create(CultureInfo.InvariantCulture, $"{speedTick}%"),
                TextAlignment = TextAlignment.Right
            };
            Canvas.SetLeft(label, 0d);
            Canvas.SetTop(label, y - 7d);
            CurveChartCanvas.Children.Add(label);
        }

        // Vertical temperature grid lines & X-axis labels
        foreach (int tempTick in TemperatureGridTicks)
        {
            double x = MapX(tempTick);
            CurveChartCanvas.Children.Add(new Line
            {
                X1 = x,
                X2 = x,
                Y1 = plotTop,
                Y2 = plotBottom,
                Stroke = gridBrush,
                StrokeThickness = 1d
            });

            string text = tempTick == FanCurveEngine.SafetyTemperatureC
                ? string.Create(CultureInfo.InvariantCulture, $"{tempTick}°C")
                : string.Create(CultureInfo.InvariantCulture, $"{tempTick}°");
            TextBlock label = new()
            {
                Width = 32d,
                FontSize = 10d,
                Foreground = axisBrush,
                Text = text,
                TextAlignment = TextAlignment.Center
            };
            double labelLeft = Math.Clamp(x - 16d, plotLeft - 8d, width - 32d);
            Canvas.SetLeft(label, labelLeft);
            Canvas.SetTop(label, plotBottom + 5d);
            CurveChartCanvas.Children.Add(label);
        }

        ObservableCollection<FanCurvePointViewModel> activePoints =
            ViewModel.SelectedFanCurveChannel == FanCurveChannel.Gpu
                ? ViewModel.GpuFanPoints
                : ViewModel.CpuFanPoints;
        if (activePoints.Count < 2)
        {
            return;
        }

        List<FanCurvePointViewModel> orderedPoints = activePoints
            .OrderBy(point => point.TemperatureC)
            .ThenBy(point => point.Index)
            .ToList();

        PointCollection linePoints = [];
        PointCollection areaPoints = [];

        double firstX = MapX(orderedPoints[0].TemperatureC);
        double firstY = MapY(orderedPoints[0].SpeedPercent);
        areaPoints.Add(new Point(plotLeft, plotBottom));
        if (firstX > plotLeft + 0.5d)
        {
            Point startLead = new(plotLeft, firstY);
            linePoints.Add(startLead);
            areaPoints.Add(startLead);
        }

        foreach (FanCurvePointViewModel point in orderedPoints)
        {
            Point coordinate = new(MapX(point.TemperatureC), MapY(point.SpeedPercent));
            linePoints.Add(coordinate);
            areaPoints.Add(coordinate);
        }

        Point lastPoint = linePoints[^1];
        if (lastPoint.X < plotRight - 0.5d)
        {
            Point endLead = new(plotRight, lastPoint.Y);
            linePoints.Add(endLead);
            areaPoints.Add(endLead);
        }

        areaPoints.Add(new Point(plotRight, plotBottom));

        CurveChartCanvas.Children.Add(new Polygon
        {
            Fill = fillBrush,
            Points = areaPoints
        });

        CurveChartCanvas.Children.Add(new Polyline
        {
            Points = linePoints,
            Stroke = curveBrush,
            StrokeThickness = 2d,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        });

        foreach (FanCurvePointViewModel point in activePoints)
        {
            _cachedCurveModelPoints.Add(point.ToModel());
        }

        // Persistent live current temperature vertical marker & evaluated target point
        _liveLine = new Line
        {
            Y1 = plotTop,
            Y2 = plotBottom,
            Stroke = liveBrush,
            StrokeThickness = 1.5d,
            StrokeDashArray = [3d, 3d],
            Visibility = Visibility.Collapsed
        };
        CurveChartCanvas.Children.Add(_liveLine);

        _liveHalo = new Ellipse
        {
            Width = 14d,
            Height = 14d,
            Fill = liveBrush,
            Opacity = 0.24d,
            Visibility = Visibility.Collapsed
        };
        CurveChartCanvas.Children.Add(_liveHalo);

        _liveDot = new Ellipse
        {
            Width = 7d,
            Height = 7d,
            Fill = liveBrush,
            Visibility = Visibility.Collapsed
        };
        CurveChartCanvas.Children.Add(_liveDot);

        // Control point nodes (highlight invalid points and locked 95 C / 100% safety endpoint)
        foreach (FanCurvePointViewModel point in activePoints)
        {
            double x = MapX(point.TemperatureC);
            double y = MapY(point.SpeedPercent);
            if (point.IsSafetyEndpoint)
            {
                Ellipse safetyHalo = new()
                {
                    Width = 16d,
                    Height = 16d,
                    Fill = safetyBrush,
                    Opacity = 0.25d
                };
                Canvas.SetLeft(safetyHalo, x - 8d);
                Canvas.SetTop(safetyHalo, y - 8d);
                CurveChartCanvas.Children.Add(safetyHalo);

                Ellipse safetyDot = new()
                {
                    Width = 8d,
                    Height = 8d,
                    Fill = safetyBrush,
                    Stroke = nodeFillBrush,
                    StrokeThickness = 1.5d
                };
                Canvas.SetLeft(safetyDot, x - 4d);
                Canvas.SetTop(safetyDot, y - 4d);
                CurveChartCanvas.Children.Add(safetyDot);
            }
            else
            {
                Ellipse node = new()
                {
                    Width = 8d,
                    Height = 8d,
                    Fill = nodeFillBrush,
                    Stroke = point.HasValidationIssue ? criticalBrush : curveBrush,
                    StrokeThickness = 2d
                };
                Canvas.SetLeft(node, x - 4d);
                Canvas.SetTop(node, y - 4d);
                CurveChartCanvas.Children.Add(node);
            }
        }

        _chartBuilt = true;
        UpdateLiveMarker();
    }

    private void UpdateLiveMarker()
    {
        if (!_chartBuilt ||
            _liveLine is null ||
            _liveHalo is null ||
            _liveDot is null ||
            _cachedCurveModelPoints.Count < 2)
        {
            return;
        }

        double liveTemperature = ViewModel.SelectedFanCurveChannel == FanCurveChannel.Gpu
            ? ViewModel.GpuTemperatureValue
            : ViewModel.CpuTemperatureValue;
        if (liveTemperature < MinChartTemperature)
        {
            _liveLine.Visibility = Visibility.Collapsed;
            _liveHalo.Visibility = Visibility.Collapsed;
            _liveDot.Visibility = Visibility.Collapsed;
            return;
        }

        double liveX = MapX(liveTemperature);
        int evaluatedSpeed = FanCurveEngine.Evaluate(
            _cachedCurveModelPoints,
            liveTemperature,
            (int)MinChartSpeed);
        double liveY = MapY(evaluatedSpeed);

        _liveLine.X1 = liveX;
        _liveLine.X2 = liveX;
        _liveLine.Y1 = _plotTop;
        _liveLine.Y2 = _plotBottom;
        _liveLine.Visibility = Visibility.Visible;

        Canvas.SetLeft(_liveHalo, liveX - 7d);
        Canvas.SetTop(_liveHalo, liveY - 7d);
        _liveHalo.Visibility = Visibility.Visible;

        Canvas.SetLeft(_liveDot, liveX - 3.5d);
        Canvas.SetTop(_liveDot, liveY - 3.5d);
        _liveDot.Visibility = Visibility.Visible;
    }
}
