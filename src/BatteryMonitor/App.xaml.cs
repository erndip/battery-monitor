using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using BatteryMonitor.Core;
using BatteryMonitor.UI;
using H.NotifyIcon;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace BatteryMonitor;

/// <summary>
/// Tray-resident host. Owns the collector for the whole session; the main window is
/// created on demand and fully destroyed when closed so its memory is released.
/// </summary>
public partial class App : Application
{
    private SingleInstance? _instance;
    private TaskbarIcon? _tray;
    private System.Windows.Controls.MenuItem? _pauseItem;
    private MainWindow? _window;
    private bool _shuttingDown;

    public static new App Current => (App)Application.Current;

    public AppSettings Settings { get; private set; } = new();
    public SampleStore Store { get; private set; } = null!;
    public Collector Collector { get; private set; } = null!;
    public RetentionService Retention { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;
        if (ArgValue(args, "--data-dir") is { } dir) AppPaths.UseDataDir(dir);
        AppPaths.EnsureCreated();

        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Error(ex.Exception, "Unhandled UI exception");
            ex.Handled = true;
        };

        if (ArgValue(args, "--seed") is { } seed)
        {
            RunSeeder(seed);
            Shutdown();
            return;
        }

        _instance = new SingleInstance();
        if (!_instance.IsFirst)
        {
            // Already running: ask that instance to show its window (or exit, for the installer).
            if (!_instance.IsBlocked) SingleInstance.Signal(exit: args.Contains("--exit"));
            else if (!args.Contains("--exit"))
                System.Windows.MessageBox.Show("Battery Monitor can't start because another account in this session is holding its lock.",
                    "Battery Monitor", System.Windows.MessageBoxButton.OK, MessageBoxImage.Warning);
            _instance.Dispose();
            _instance = null;
            Shutdown();
            return;
        }
        if (args.Contains("--exit"))
        {
            Shutdown();
            return;
        }

        Settings = AppSettings.Load(AppPaths.Settings);
        Store = new SampleStore(AppPaths.Database);
        Collector = new Collector(new BatteryReader(), Store, Settings.PollInterval);
        Retention = new RetentionService(Store, () => Settings.Retention);
        Collector.SampleCollected += s => Dispatcher.BeginInvoke(() => UpdateTray(s));
        Collector.Start();

        // A simple UI doesn't need a Direct3D device, which would otherwise stay
        // resident for the life of this long-running process after the window closes.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        ApplyTheme();
        if (ScrollBehavior.Speeds.TryGetValue(Settings.ScrollSpeed, out var pixels)) ScrollBehavior.PixelsPerNotch = pixels;
        CreateTray();
        _instance.Listen(
            onShow: () => Dispatcher.BeginInvoke(new Action(ShowMainWindow)),
            onExit: () => Dispatcher.BeginInvoke(new Action(ExitApp)));
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SessionEnding += (_, _) => Collector.Flush();
        Log.Info($"Started v{typeof(App).Assembly.GetName().Version} poll={Settings.PollSeconds}s retention={Settings.RetentionHours}h");

        bool launchedAtLogin = args.Contains(StartupManager.StartupArg);
        if (!(launchedAtLogin && Settings.StartMinimized)) ShowMainWindow();
    }

    private static string? ArgValue(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static void RunSeeder(string spec)
    {
        // --seed DAYS:INTERVAL_SECONDS, e.g. 31:1
        var parts = spec.Split(':');
        double days = double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
        int interval = parts.Length > 1 ? int.Parse(parts[1]) : 60;
        var store = new SampleStore(AppPaths.Database);
        long rows = Seeder.Seed(store, TimeSpan.FromDays(days), TimeSpan.FromSeconds(interval));
        store.Compact();
        Log.Info($"Seeded {rows} rows ({days} days @ {interval}s); file {store.FileSizeBytes()} bytes");
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) Collector.Flush();
        else if (e.Mode is PowerModes.Resume or PowerModes.StatusChange) Collector.PollNow();
    }

    #region Tray

    private void CreateTray()
    {
        var menu = new ContextMenu();
        menu.Items.Add(MenuItem("Open Battery Monitor", SymbolRegular.Open24, (_, _) => ShowMainWindow()));
        _pauseItem = MenuItem("Pause logging", SymbolRegular.Pause24, (_, _) => TogglePause());
        menu.Items.Add(_pauseItem);
        menu.Items.Add(MenuItem("Settings", SymbolRegular.Settings24, (_, _) => ShowMainWindow(settings: true)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem("Exit", SymbolRegular.Dismiss24, (_, _) => ExitApp()));

        _tray = new TaskbarIcon
        {
            ToolTipText = "Battery Monitor",
            IconSource = new BitmapImage(new Uri("pack://application:,,,/Assets/app.ico")),
            ContextMenu = menu,
            NoLeftClickDelay = true,
        };
        _tray.TrayLeftMouseUp += (_, _) => ShowMainWindow();
        _tray.ForceCreate(false);
    }

    private static System.Windows.Controls.MenuItem MenuItem(string header, SymbolRegular icon, RoutedEventHandler onClick)
    {
        var item = new System.Windows.Controls.MenuItem { Header = header, Icon = new SymbolIcon(icon) };
        item.Click += onClick;
        return item;
    }

    private void TogglePause()
    {
        Collector.Paused = !Collector.Paused;
        if (Collector.Paused) Collector.Flush();
        else Collector.PollNow();
        _pauseItem!.Header = Collector.Paused ? "Resume logging" : "Pause logging";
        _pauseItem.Icon = new SymbolIcon(Collector.Paused ? SymbolRegular.Play24 : SymbolRegular.Pause24);
        if (Collector.Latest is { } s) UpdateTray(s);
    }

    private void UpdateTray(Sample s)
    {
        if (_tray is null) return;
        string state = Formatting.StateText(s);
        string power = s.RateMw is { } r && r != 0 ? $", {Math.Abs(r) / 1000.0:0.0} W" : "";
        string paused = Collector.Paused ? "\nLogging paused" : "";
        _tray.ToolTipText = $"Battery Monitor\n{s.ChargePercent:0}% · {state}{power}{paused}";
    }

    #endregion

    public void ShowMainWindow() => ShowMainWindow(settings: false);

    public void ShowMainWindow(bool settings)
    {
        if (_shuttingDown) return;
        if (_window is null)
        {
            _window = new MainWindow();
            _window.Closed += (_, _) =>
            {
                _window = null;
                // Hand the chart/visual memory back promptly; we live in the tray for days.
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                var gc = GC.GetGCMemoryInfo();
                Log.Info($"Window closed; managed heap {GC.GetTotalMemory(false) >> 20} MB, committed {gc.TotalCommittedBytes >> 20} MB");
            };
            _window.Show();
        }
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        if (settings) _window.ShowSettings();
    }

    public void SaveSettings()
    {
        try
        {
            Settings.Save(AppPaths.Settings);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Saving settings failed");
        }
    }

    public void ApplyTheme()
    {
        var theme = Settings.Theme switch
        {
            "Light" => ApplicationTheme.Light,
            "Dark" => ApplicationTheme.Dark,
            _ => SystemUsesLightTheme() ? ApplicationTheme.Light : ApplicationTheme.Dark,
        };
        ApplicationThemeManager.Apply(theme, WindowBackdropType.Mica, updateAccent: true);
    }

    private static bool SystemUsesLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int v && v != 0;
    }

    public void ExitApp()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        _window?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _tray?.Dispose();
        Retention?.Dispose();
        Collector?.Dispose();
        if (Store is not null) Log.Info("Exited");
        // Released last, so a new copy can't start until our data is flushed.
        _instance?.Dispose();
        base.OnExit(e);
    }
}
