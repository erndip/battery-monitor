using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BatteryMonitor.Core;
using ScottPlot;
using ScottPlot.Plottables;
using ScottPlot.WPF;
using Wpf.Ui.Appearance;
using Color = ScottPlot.Color;

namespace BatteryMonitor.UI;

/// <summary>
/// One expandable statistic. The chart control is created on first expand (collapsed
/// sections cost almost nothing) and follows the live edge until the user pans or
/// zooms; double-click returns it to live. Zooming in re-queries the store so detail
/// isn't limited by the downsampling of the full range.
/// </summary>
public partial class StatSection : UserControl
{
    private readonly Func<long, long, Task<List<Sample>>> _fetch;
    private readonly DispatcherTimer _zoomDebounce;
    private WpfPlot? _plot;
    private VerticalLine? _hoverLine;
    private Marker? _hoverMarker;
    private double[] _xs = [], _ys = [];
    private IReadOnlyList<Sample> _data = [];
    private BatteryInfo? _info;
    private long _gapMs;
    private DateTime _from, _to;
    private bool _follow = true;
    private bool _rendering;
    private (double From, double To) _loadedSpan;

    public StatDefinition Definition { get; }

    public event Action<StatSection, bool>? ExpandedChanged;

    public StatSection(StatDefinition definition, bool expanded, Func<long, long, Task<List<Sample>>> fetch)
    {
        InitializeComponent();
        Definition = definition;
        _fetch = fetch;
        TitleText.Text = definition.Title;
        DescriptionText.Text = definition.Description;
        Spark.Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(
            definition.Color.R, definition.Color.G, definition.Color.B));
        _zoomDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _zoomDebounce.Tick += async (_, _) =>
        {
            _zoomDebounce.Stop();
            await RefetchVisibleAsync();
        };
        Expander.IsExpanded = expanded;
    }

    public bool IsExpanded => Expander.IsExpanded;

    /// <summary>Called by the monitor view with the shared history whenever it changes.</summary>
    public void Update(IReadOnlyList<Sample> data, BatteryInfo? info, long gapMs, DateTime from, DateTime to, bool resetView)
    {
        _info = info;
        if (resetView) _follow = true;
        UpdateHeader(data, info);
        if (!_follow) return; // keep whatever the user zoomed into
        _data = data;
        _gapMs = gapMs;
        _from = from;
        _to = to;
        if (IsExpanded) Render();
    }

    private void UpdateHeader(IReadOnlyList<Sample> data, BatteryInfo? info)
    {
        double? latest = data.Count > 0 ? Definition.Value(data[^1], info) : null;
        ValueText.Text = Definition.FormatValue(latest);

        if (Definition.Key == "health" && info is not null)
            DescriptionText.Text = $"Full charge {info.FullMwh / 1000.0:0.0} Wh of {info.DesignMwh / 1000.0:0.0} Wh design"
                + (info.CycleCount is { } c ? $" Â· {c} cycles" : "");

        // Sparkline: at most ~60 points spread over the loaded range.
        var points = new PointCollection();
        int stride = Math.Max(1, data.Count / 60);
        var values = new List<double>();
        for (int i = 0; i < data.Count; i += stride)
            if (Definition.Value(data[i], info) is { } v && !double.IsNaN(v)) values.Add(v);
        if (values.Count > 1)
        {
            double min = Definition.YMin ?? values.Min(), max = Definition.YMax ?? values.Max();
            if (max - min < 1e-9) { min -= 1; max += 1; }
            double w = SparkCanvas.Width, h = SparkCanvas.Height;
            for (int i = 0; i < values.Count; i++)
                points.Add(new Point(i * w / (values.Count - 1), h - 1 - (values[i] - min) / (max - min) * (h - 2)));
        }
        Spark.Points = points;
    }

    private void EnsurePlot()
    {
        if (_plot is not null) return;
        _plot = new WpfPlot();
        _plot.UserInputProcessor.DoubleLeftClickBenchmark(false);
        _plot.MouseMove += OnPlotMouseMove;
        _plot.MouseLeave += (_, _) => HideHover();
        _plot.PreviewMouseDown += (_, e) => { if (e.ClickCount == 1) StopFollowing(); };
        _plot.PreviewMouseWheel += (_, _) => StopFollowing();
        _plot.MouseDoubleClick += (_, _) => ResumeFollowing();
        _plot.Plot.RenderManager.AxisLimitsChanged += (_, _) =>
        {
            if (!_rendering && !_follow) Dispatcher.BeginInvoke(() => { _zoomDebounce.Stop(); _zoomDebounce.Start(); });
        };
        ChartHost.Children.Insert(0, _plot);
        ApplicationThemeManager.Changed += OnThemeChanged;
        Unloaded += (_, _) => ApplicationThemeManager.Changed -= OnThemeChanged;
    }

    private void OnThemeChanged(ApplicationTheme theme, System.Windows.Media.Color accent)
    {
        if (_plot is not null) Render(keepLimits: true);
    }

    private void Render(bool keepLimits = false)
    {
        EnsurePlot();
        var plot = _plot!.Plot;
        var limits = plot.Axes.GetLimits();
        _rendering = true;
        try
        {
            BuildSeries();
            plot.Clear();
            ApplyStyle(plot);

            EmptyText.Visibility = _ys.Any(y => !double.IsNaN(y)) ? Visibility.Collapsed : Visibility.Visible;
            if (_xs.Length > 0)
            {
                var scatter = plot.Add.Scatter(_xs, _ys);
                scatter.Color = Definition.Color;
                scatter.LineWidth = 1.6f;
                scatter.MarkerSize = _xs.Length < 3 ? 5 : 0;
                if (Definition.Step) scatter.ConnectStyle = ConnectStyle.StepHorizontal;
                else
                {
                    scatter.FillY = true;
                    scatter.FillYValue = Definition.YMin ?? 0;
                    scatter.FillYColor = Definition.Color.WithAlpha(40);
                }
            }

            _hoverLine = plot.Add.VerticalLine(0);
            _hoverLine.Color = Definition.Color.WithAlpha(160);
            _hoverLine.LineWidth = 1;
            _hoverLine.IsVisible = false;
            _hoverMarker = plot.Add.Marker(0, 0);
            _hoverMarker.Color = Definition.Color;
            _hoverMarker.Size = 8;
            _hoverMarker.IsVisible = false;

            if (keepLimits) plot.Axes.SetLimits(limits);
            else SetLimits(_from.ToOADate(), _to.ToOADate());
            _loadedSpan = (_from.ToOADate(), _to.ToOADate());
        }
        finally
        {
            _rendering = false;
        }
        _plot.Refresh();
    }

    private void BuildSeries()
    {
        var xs = new List<double>(_data.Count + 8);
        var ys = new List<double>(_data.Count + 8);
        long prev = long.MinValue;
        foreach (var s in _data)
        {
            if (prev != long.MinValue && s.TimestampMs - prev > _gapMs)
            {
                // Break the line across sleep/shutdown gaps.
                xs.Add(DateTime.FromOADate((xs[^1] + s.LocalTime.ToOADate()) / 2).ToOADate());
                ys.Add(double.NaN);
            }
            xs.Add(s.LocalTime.ToOADate());
            ys.Add(Definition.Value(s, _info) ?? double.NaN);
            prev = s.TimestampMs;
        }
        _xs = [.. xs];
        _ys = [.. ys];
    }

    private void SetLimits(double x1, double x2)
    {
        var plot = _plot!.Plot;
        plot.Axes.SetLimitsX(x1, x2);

        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        for (int i = 0; i < _xs.Length; i++)
        {
            if (_xs[i] < x1 || _xs[i] > x2 || double.IsNaN(_ys[i])) continue;
            min = Math.Min(min, _ys[i]);
            max = Math.Max(max, _ys[i]);
        }
        if (double.IsInfinity(min)) { min = 0; max = 1; }
        double pad = Math.Max((max - min) * 0.1, 0.05 * Math.Max(Math.Abs(max), 1));
        double lo = Definition.YMin ?? min - pad, hi = Definition.YMax ?? max + pad;
        if (Definition.YMin is { } fixedLo && min < fixedLo) lo = min - pad;
        if (Definition.YMax is { } fixedHi && max > fixedHi) hi = max + pad;
        plot.Axes.SetLimitsY(lo, hi);
    }

    private void ApplyStyle(Plot plot)
    {
        bool dark = ApplicationThemeManager.GetAppTheme() != ApplicationTheme.Light;
        var text = dark ? Color.FromHex("#A0A0A0") : Color.FromHex("#5F5F5F");
        plot.FigureBackground.Color = ScottPlot.Colors.Transparent;
        plot.DataBackground.Color = ScottPlot.Colors.Transparent;
        plot.Axes.Color(text);
        plot.Axes.FrameColor(dark ? Color.FromHex("#3A3A3A") : Color.FromHex("#D0D0D0"));
        plot.Grid.MajorLineColor = dark ? Color.FromHex("#FFFFFF14") : Color.FromHex("#0000001A");
        plot.Axes.DateTimeTicksBottom();
        plot.Axes.Bottom.TickLabelStyle.FontSize = 11;
        plot.Axes.Left.TickLabelStyle.FontSize = 11;
        if (Definition.LevelLabels is { } labels)
            plot.Axes.Left.SetTicks([.. Enumerable.Range(0, labels.Length).Select(i => (double)i)], labels);
    }

    private void OnPlotMouseMove(object sender, MouseEventArgs e)
    {
        if (_plot is null || _xs.Length == 0 || _hoverLine is null || _hoverMarker is null) return;
        var c = _plot.Plot.GetCoordinates(_plot.GetPlotPixelPosition(e));
        int i = NearestIndex(c.X);
        if (i < 0) { HideHover(); return; }

        _hoverLine.X = _xs[i];
        _hoverLine.IsVisible = true;
        _hoverMarker.Location = new Coordinates(_xs[i], _ys[i]);
        _hoverMarker.IsVisible = true;
        HoverText.Text = $"{DateTime.FromOADate(_xs[i]):ddd HH:mm:ss}   {Definition.FormatValue(_ys[i])}";
        _plot.Refresh();
    }

    private int NearestIndex(double x)
    {
        int i = Array.BinarySearch(_xs, x);
        if (i < 0) i = ~i;
        int best = -1;
        double bestDist = double.MaxValue;
        // Look a few points either side, skipping NaN gap markers.
        for (int j = Math.Max(0, i - 3); j < Math.Min(_xs.Length, i + 3); j++)
        {
            if (double.IsNaN(_ys[j])) continue;
            double d = Math.Abs(_xs[j] - x);
            if (d < bestDist) { bestDist = d; best = j; }
        }
        return best;
    }

    private void HideHover()
    {
        if (_hoverLine is null || _hoverMarker is null || !_hoverLine.IsVisible) return;
        _hoverLine.IsVisible = false;
        _hoverMarker.IsVisible = false;
        HoverText.Text = "";
        _plot?.Refresh();
    }

    private void StopFollowing()
    {
        if (!_follow) return;
        _follow = false;
        HoverText.Text = "Paused Â· double-click to return to live";
    }

    private void ResumeFollowing()
    {
        _follow = true;
        HoverText.Text = "";
        ExpandedChanged?.Invoke(this, true); // asks the monitor view to push current data
    }

    private async Task RefetchVisibleAsync()
    {
        if (_plot is null || _follow) return;
        var limits = _plot.Plot.Axes.GetLimits();
        double span = limits.Right - limits.Left;
        double loaded = _loadedSpan.To - _loadedSpan.From;
        // Only re-query when the view is meaningfully narrower or has moved outside what was loaded.
        bool zoomedIn = span < loaded * 0.6;
        bool movedOut = limits.Left < _loadedSpan.From || limits.Right > _loadedSpan.To;
        if (!zoomedIn && !movedOut) return;

        var from = DateTime.FromOADate(limits.Left - span * 0.25);
        var to = DateTime.FromOADate(limits.Right + span * 0.25);
        var data = await _fetch(new DateTimeOffset(from).ToUnixTimeMilliseconds(), new DateTimeOffset(to).ToUnixTimeMilliseconds());
        if (_follow) return;
        _data = data;
        _from = from;
        _to = to;
        Render(keepLimits: true);
    }

    private void OnExpanded(object sender, RoutedEventArgs e)
    {
        ExpandedChanged?.Invoke(this, true);
    }

    private void OnCollapsed(object sender, RoutedEventArgs e)
    {
        // Drop the chart entirely; it is rebuilt on the next expand.
        if (_plot is not null)
        {
            ChartHost.Children.Remove(_plot);
            ApplicationThemeManager.Changed -= OnThemeChanged;
            _plot = null;
            _hoverLine = null;
            _hoverMarker = null;
        }
        _follow = true;
        ExpandedChanged?.Invoke(this, false);
    }
}
