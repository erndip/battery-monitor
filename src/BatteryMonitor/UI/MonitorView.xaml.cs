using System.Windows;
using System.Windows.Controls;
using BatteryMonitor.Core;
using Microsoft.Win32;

namespace BatteryMonitor.UI;

/// <summary>
/// Header with the live reading plus one <see cref="StatSection"/> per statistic.
/// History for the selected range is loaded (downsampled) from disk, merged with the
/// collector's unflushed samples, and then extended live as new samples arrive.
/// </summary>
public partial class MonitorView : UserControl
{
    private static readonly (int Minutes, string Label)[] Ranges =
    [
        (15, "15 minutes"), (60, "1 hour"), (6 * 60, "6 hours"), (24 * 60, "24 hours"),
        (3 * 24 * 60, "3 days"), (7 * 24 * 60, "7 days"), (14 * 24 * 60, "14 days"), (31 * 24 * 60, "31 days"),
    ];

    private static readonly TimeSpan RecentWindow = TimeSpan.FromHours(1);

    private readonly App _app = App.Current;
    private readonly List<StatSection> _sections = [];
    private List<Sample> _history = [];
    private List<Sample> _recent = []; // raw (never downsampled) last hour, for the side-panel averages
    private int _appendedSinceLoad;
    private DateTime _from, _to;
    private bool _attached;
    private int _loadVersion;

    public MonitorView()
    {
        InitializeComponent();
        foreach (var def in StatDefinition.All)
        {
            var section = new StatSection(def, _app.Settings.ExpandedSections.Contains(def.Key), QueryAsync);
            section.ExpandedChanged += OnSectionExpandedChanged;
            _sections.Add(section);
            Sections.Children.Add(section);
        }
        PopulateRanges();

        _app.Collector.SampleCollected += OnSampleCollected;
        _attached = true;
        if (_app.Collector.Latest is { } latest) UpdateHeader(latest);
        Loaded += (_, _) => Refresh();
    }

    public void Detach()
    {
        if (!_attached) return;
        _app.Collector.SampleCollected -= OnSampleCollected;
        _attached = false;
    }

    private TimeSpan Range => TimeSpan.FromMinutes(_app.Settings.ChartRangeMinutes);

    private void PopulateRanges()
    {
        RangeBox.SelectionChanged -= OnRangeChanged;
        RangeBox.Items.Clear();
        int max = _app.Settings.RetentionHours * 60;
        foreach (var (minutes, label) in Ranges)
            if (minutes <= max) RangeBox.Items.Add(new ComboBoxItem { Content = label, Tag = minutes });
        if (Ranges.All(r => r.Minutes != max))
            RangeBox.Items.Add(new ComboBoxItem { Content = $"All ({AppSettings.FormatDuration(TimeSpan.FromMinutes(max))})", Tag = max });

        var selected = RangeBox.Items.Cast<ComboBoxItem>()
            .LastOrDefault(i => (int)i.Tag <= _app.Settings.ChartRangeMinutes) ?? (ComboBoxItem)RangeBox.Items[0];
        RangeBox.SelectedItem = selected;
        _app.Settings.ChartRangeMinutes = (int)selected.Tag;
        RangeBox.SelectionChanged += OnRangeChanged;
    }

    /// <summary>Reloads everything from disk + RAM (range change, settings change, returning to this page).</summary>
    public async void Refresh()
    {
        PopulateRanges();
        int version = ++_loadVersion;
        var to = DateTime.Now;
        var from = to - Range;
        long toMs = new DateTimeOffset(to).ToUnixTimeMilliseconds();
        var dataTask = QueryAsync(new DateTimeOffset(from).ToUnixTimeMilliseconds(), toMs);
        // An hour is at most 3,600 rows even at 1-second polling, so load it raw.
        var recentTask = QueryAsync(toMs - (long)RecentWindow.TotalMilliseconds, toMs, maxPoints: 10_000);
        var data = await dataTask;
        var recent = await recentTask;
        if (version != _loadVersion) return; // a newer load superseded this one

        _history = data;
        _recent = recent;
        _appendedSinceLoad = 0;
        _from = from;
        _to = to;
        PushToSections(resetView: true);
        UpdateStatus();
    }

    private Task<List<Sample>> QueryAsync(long fromMs, long toMs) => QueryAsync(fromMs, toMs, SizeEstimator.ChartMaxPoints);

    private Task<List<Sample>> QueryAsync(long fromMs, long toMs, int maxPoints)
    {
        var pending = _app.Collector.PendingSnapshot();
        var store = _app.Store;
        return Task.Run(() =>
        {
            try
            {
                var stored = store.Query(fromMs, toMs, maxPoints);
                return HistoryMerger.Merge(stored, pending, fromMs, toMs);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "History query failed");
                return pending.Where(s => s.TimestampMs >= fromMs && s.TimestampMs <= toMs).ToList();
            }
        });
    }

    private void OnSampleCollected(Sample sample)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_attached) return;
            UpdateHeader(sample);

            _to = DateTime.Now;
            _from = _to - Range;
            TrimAndAppend(_history, new DateTimeOffset(_from).ToUnixTimeMilliseconds(), sample);
            TrimAndAppend(_recent, sample.TimestampMs - (long)RecentWindow.TotalMilliseconds, sample);

            // Live samples are raw; once enough pile up, re-downsample from disk to keep RAM bounded.
            if (++_appendedSinceLoad > SizeEstimator.ChartMaxPoints / 2)
                Refresh();
            else
                PushToSections(resetView: false);
        });
    }

    private static void TrimAndAppend(List<Sample> list, long cutoffMs, Sample sample)
    {
        int stale = 0;
        while (stale < list.Count && list[stale].TimestampMs < cutoffMs) stale++;
        if (stale > 0) list.RemoveRange(0, stale);
        list.Add(sample);
    }

    private void PushToSections(bool resetView)
    {
        var info = _app.Collector.LatestInfo;
        long gap = HistoryMerger.GapThresholdMs(_app.Settings.PollInterval, _history);
        bool hasTemperature = _history.Any(s => s.TempDeciC is not null) || _app.Collector.Latest?.TempDeciC is not null;
        foreach (var section in _sections)
        {
            if (section.Definition.Key == "temperature")
            {
                section.Visibility = hasTemperature ? Visibility.Visible : Visibility.Collapsed;
                if (!hasTemperature) continue;
            }
            section.Update(_history, _recent, info, gap, _from, _to, resetView);
        }
    }

    private void UpdateHeader(Sample s)
    {
        ChargeText.Text = $"{s.ChargePercent:0}%";
        ChargeBar.Value = double.IsNaN(s.ChargePercent) ? 0 : s.ChargePercent;
        StateText.Text = Formatting.StateText(s) + (_app.Collector.Paused ? " · logging paused" : "");
        PowerText.Text = s.RateMw is { } r ? $"{r / 1000.0:+0.0;-0.0;0.0} W" : "—";
        bool charging = s.Flags.HasFlag(PowerFlags.Charging);
        TimeLabel.Text = charging ? "Time to full" : "Time remaining";
        TimeText.Text = s.Flags.HasFlag(PowerFlags.AcOnline) && !charging ? "—" : Formatting.Duration(s.TimeRemainingSec);
        CapacityText.Text = $"{s.RemainingMwh / 1000.0:0.0} / {s.FullMwh / 1000.0:0.0} Wh";
        VoltageText.Text = s.VoltageMv is { } v ? $"{v / 1000.0:0.00} V" : "—";

        var info = _app.Collector.LatestInfo;
        HealthText.Text = info is { DesignMwh: > 0 } ? $"{info.HealthPercent:0}%" : "—";
        CyclesText.Text = info?.CycleCount?.ToString() ?? "—";
    }

    private void UpdateStatus()
    {
        var settings = _app.Settings;
        StatusText.Text = _app.Collector.Paused
            ? "Logging paused"
            : $"Logging every {AppSettings.FormatDuration(settings.PollInterval)} · keeping {AppSettings.FormatDuration(settings.Retention)}";
    }

    private void OnRangeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RangeBox.SelectedItem is not ComboBoxItem { Tag: int minutes }) return;
        _app.Settings.ChartRangeMinutes = minutes;
        _app.SaveSettings();
        Refresh();
    }

    private void OnSectionExpandedChanged(StatSection section, bool expanded)
    {
        var keys = _app.Settings.ExpandedSections;
        keys.Remove(section.Definition.Key);
        if (expanded) keys.Add(section.Definition.Key);
        _app.SaveSettings();
        if (expanded)
            section.Update(_history, _recent, _app.Collector.LatestInfo,
                HistoryMerger.GapThresholdMs(_app.Settings.PollInterval, _history), _from, _to, resetView: true);
    }

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export battery history",
            Filter = "CSV files (*.csv)|*.csv",
            FileName = $"battery-history-{DateTime.Now:yyyyMMdd-HHmm}.csv",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        var from = new DateTimeOffset(DateTime.Now - Range).ToUnixTimeMilliseconds();
        var to = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        StatusText.Text = "Exporting…";
        try
        {
            await Task.Run(() =>
            {
                _app.Collector.Flush();
                _app.Store.ExportCsv(dialog.FileName, from, to);
            });
            StatusText.Text = $"Exported to {dialog.FileName}";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "CSV export failed");
            StatusText.Text = $"Export failed: {ex.Message}";
        }
    }
}
