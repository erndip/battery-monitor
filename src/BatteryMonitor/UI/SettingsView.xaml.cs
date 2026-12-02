using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BatteryMonitor.Core;
using Wpf.Ui.Controls;
using MessageBox = Wpf.Ui.Controls.MessageBox;
using MessageBoxResult = Wpf.Ui.Controls.MessageBoxResult;

namespace BatteryMonitor.UI;

public partial class SettingsView : UserControl
{
    private readonly App _app = App.Current;
    private readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _loading = true;
    private long _rows;
    private long _fileBytes;

    public SettingsView()
    {
        InitializeComponent();
        var settings = _app.Settings;

        foreach (int s in AppSettings.PollPresets)
            PollBox.Items.Add(new ComboBoxItem { Content = Label(TimeSpan.FromSeconds(s), "Every "), Tag = s });
        foreach (int h in AppSettings.RetentionPresets)
            RetentionBox.Items.Add(new ComboBoxItem { Content = Label(TimeSpan.FromHours(h), ""), Tag = h });
        Select(PollBox, settings.PollSeconds);
        Select(RetentionBox, settings.RetentionHours);
        Select(ThemeBox, settings.Theme);
        Select(ScrollSpeedBox, settings.ScrollSpeed);
        StartupSwitch.IsChecked = StartupManager.IsEnabled;
        MinimizedSwitch.IsChecked = settings.StartMinimized;

        DataFolderText.Text = AppPaths.DataDir;
        DataFolderText.ToolTip = AppPaths.DataDir;
        VersionText.Text = typeof(App).Assembly.GetName().Version?.ToString(3);
        _loading = false;

        _liveTimer.Tick += (_, _) => RefreshLive();
        Loaded += (_, _) => { RefreshLive(); _liveTimer.Start(); };
        Unloaded += (_, _) => _liveTimer.Stop();
    }

    public void Detach() => _liveTimer.Stop();

    private static string Label(TimeSpan t, string prefix) =>
        prefix.Length > 0 && t == TimeSpan.FromSeconds(1) ? "Every second" : prefix + AppSettings.FormatDuration(t);

    private static void Select(ComboBox box, object tag)
    {
        box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, tag))
            ?? box.Items.Cast<ComboBoxItem>().FirstOrDefault();
    }

    /// <summary>File size, row count and the process's memory, which change on their own.</summary>
    private async void RefreshLive()
    {
        var store = _app.Store;
        (long rows, long bytes, long? oldest) = await Task.Run(() => (store.RowCount(), store.FileSizeBytes(), store.OldestTimestamp()));
        _rows = rows;
        _fileBytes = bytes;
        OldestText.Text = oldest is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("g") : "—";

        var memory = _app.Collector.Memory;
        CalcRamActual.Text = $"{SizeEstimator.FormatBytes(memory.CurrentBytes)} / {SizeEstimator.FormatBytes(memory.AverageBytes)} (private bytes, this process)";
        SourceText.Text = _app.Collector.SourceName;
        if (_app.Collector.LatestInfo is { } info)
        {
            BatteryText.Text = string.Join(" · ", new[] { info.Manufacturer, info.DeviceName, info.Chemistry }.Where(s => !string.IsNullOrEmpty(s)));
            DesignText.Text = info.DesignMwh > 0 ? $"{info.DesignMwh / 1000.0:0.0} Wh (full charge now {info.FullMwh / 1000.0:0.0} Wh)" : "Not reported";
        }
        UpdateCalculator();
    }

    private void UpdateCalculator()
    {
        var settings = _app.Settings;
        var poll = settings.PollInterval;
        long samples = SizeEstimator.SampleCount(settings.Retention, poll);
        double bytesPerRow = SizeEstimator.BytesPerRow(_fileBytes, _rows);
        bool calibrated = _rows >= SizeEstimator.CalibrationMinRows;

        CalcRecords.Text = $"{samples:N0}  ({AppSettings.FormatDuration(settings.Retention)} ÷ {AppSettings.FormatDuration(poll)})";
        CalcDisk.Text = $"{SizeEstimator.FormatBytes(SizeEstimator.DiskBytes(samples, bytesPerRow))}  " +
            $"at {bytesPerRow:0} bytes/record ({(calibrated ? "measured from your database" : "typical")})";
        CalcCurrentDisk.Text = $"{SizeEstimator.FormatBytes(_fileBytes)}  ({_rows:N0} records)";
        CalcWrites.Text = poll >= Collector.FlushInterval
            ? "After every sample"
            : $"Every {AppSettings.FormatDuration(Collector.FlushInterval)} ({Math.Ceiling(Collector.FlushInterval / poll):0} samples per write), plus before sleep and shutdown";
        CalcBuffer.Text = SizeEstimator.FormatBytes(SizeEstimator.BufferBytes(poll));
        CalcRamTray.Text = $"≈ {SizeEstimator.FormatBytes(SizeEstimator.TrayRamBytes(poll))}";
        CalcRamWindow.Text = $"≈ {SizeEstimator.FormatBytes(SizeEstimator.WindowRamBytes(poll))}";
        CalcRamAfter.Text = $"≈ {SizeEstimator.FormatBytes(SizeEstimator.TrayAfterWindowRamBytes(poll))}";
    }

    private void OnPollChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PollBox.SelectedItem is not ComboBoxItem { Tag: int seconds }) return;
        _app.Settings.PollSeconds = seconds;
        _app.SaveSettings();
        _app.Collector.Interval = _app.Settings.PollInterval;
        UpdateCalculator();
    }

    private async void OnRetentionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || RetentionBox.SelectedItem is not ComboBoxItem { Tag: int hours }) return;
        var settings = _app.Settings;
        int previous = settings.RetentionHours;
        if (hours < previous)
        {
            var cutoff = DateTimeOffset.UtcNow.AddHours(-hours).ToUnixTimeMilliseconds();
            if (_app.Store.OldestTimestamp() is { } oldest && oldest < cutoff)
            {
                var result = await new MessageBox
                {
                    Title = "Delete older history?",
                    Content = $"Keeping only {AppSettings.FormatDuration(TimeSpan.FromHours(hours))} will permanently delete records older than " +
                              $"{DateTimeOffset.FromUnixTimeMilliseconds(cutoff).LocalDateTime:g}.",
                    PrimaryButtonText = "Delete",
                    CloseButtonText = "Cancel",
                }.ShowDialogAsync();
                if (result != MessageBoxResult.Primary)
                {
                    _loading = true;
                    Select(RetentionBox, previous);
                    _loading = false;
                    return;
                }
            }
        }

        settings.RetentionHours = hours;
        settings.Clamp();
        _app.SaveSettings();
        if (hours < previous) await Task.Run(_app.Retention.RunNow);
        RefreshLive();
    }

    private void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        try
        {
            StartupManager.SetEnabled(StartupSwitch.IsChecked == true);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Changing startup registration failed");
        }
        StartupSwitch.IsChecked = StartupManager.IsEnabled;
    }

    private void OnMinimizedToggled(object sender, RoutedEventArgs e)
    {
        _app.Settings.StartMinimized = MinimizedSwitch.IsChecked == true;
        _app.SaveSettings();
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ThemeBox.SelectedItem is not ComboBoxItem { Tag: string theme }) return;
        _app.Settings.Theme = theme;
        _app.SaveSettings();
        _app.ApplyTheme();
    }

    private void OnScrollSpeedChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ScrollSpeedBox.SelectedItem is not ComboBoxItem { Tag: string speed }) return;
        _app.Settings.ScrollSpeed = speed;
        _app.SaveSettings();
        ScrollBehavior.PixelsPerNotch = ScrollBehavior.Speeds[speed];
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        // Hand the folder itself to the shell rather than building an explorer.exe command
        // line, so nothing in the path can be parsed as extra arguments.
        if (Directory.Exists(AppPaths.DataDir))
            Process.Start(new ProcessStartInfo(AppPaths.DataDir) { UseShellExecute = true });
    }
}
