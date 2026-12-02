using System.Windows;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace BatteryMonitor.UI;

public partial class MainWindow : FluentWindow
{
    private readonly MonitorView _monitor = new();
    private SettingsView? _settings;

    public MainWindow()
    {
        InitializeComponent();
        if (App.Current.Settings.Theme == "System") SystemThemeWatcher.Watch(this);
        Page.Content = _monitor;
        Closed += (_, _) =>
        {
            _monitor.Detach();
            _settings?.Detach();
        };
    }

    public void ShowSettings()
    {
        _settings ??= new SettingsView();
        Page.Content = _settings;
        MonitorNav.Appearance = ControlAppearance.Transparent;
        SettingsNav.Appearance = ControlAppearance.Secondary;
    }

    private void OnMonitorNav(object sender, RoutedEventArgs e)
    {
        Page.Content = _monitor; // its Loaded handler reloads history
        MonitorNav.Appearance = ControlAppearance.Secondary;
        SettingsNav.Appearance = ControlAppearance.Transparent;
    }

    private void OnSettingsNav(object sender, RoutedEventArgs e) => ShowSettings();
}
