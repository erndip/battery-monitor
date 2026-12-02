using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScottPlot.WPF;

namespace BatteryMonitor.UI;

/// <summary>
/// Smooth, delta-proportional wheel scrolling for a ScrollViewer.
/// Stock WPF scrolls a fixed 48 px per wheel *message*, and touchpads send many small
/// messages per gesture, which makes pages fly. This scrolls by the actual delta and
/// eases toward the target. It also claims plain wheel input before charts see it,
/// so scrolling the page never zooms a chart; Ctrl + wheel over a chart is left to it.
/// </summary>
public static class ScrollBehavior
{
    /// <summary>Keys match <see cref="Core.AppSettings.ScrollSpeeds"/>.</summary>
    public static readonly Dictionary<string, double> Speeds = new()
    {
        ["Slow"] = 20,
        ["Normal"] = 40,
        ["Fast"] = 80,
    };

    /// <summary>Pixels scrolled per standard wheel notch (delta 120).</summary>
    public static double PixelsPerNotch { get; set; } = Speeds["Normal"];

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(ScrollBehavior), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    private sealed class State
    {
        public double Target;
        public bool Animating;
        public EventHandler? Tick;
    }

    private static readonly ConditionalWeakTable<ScrollViewer, State> States = new();

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer viewer) return;
        viewer.PreviewMouseWheel -= OnPreviewMouseWheel;
        if ((bool)e.NewValue) viewer.PreviewMouseWheel += OnPreviewMouseWheel;
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var viewer = (ScrollViewer)sender;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && IsOverChart(e.OriginalSource as DependencyObject))
            return; // chart zoom

        e.Handled = true;
        var state = States.GetOrCreateValue(viewer);
        double from = state.Animating ? state.Target : viewer.VerticalOffset;
        state.Target = Math.Clamp(from - e.Delta / 120.0 * PixelsPerNotch, 0, viewer.ScrollableHeight);
        if (state.Animating) return;

        state.Animating = true;
        state.Tick = (_, _) =>
        {
            double offset = viewer.VerticalOffset;
            double step = (state.Target - offset) * 0.3;
            if (Math.Abs(state.Target - offset) < 0.5 || !viewer.IsLoaded)
            {
                viewer.ScrollToVerticalOffset(state.Target);
                CompositionTarget.Rendering -= state.Tick;
                state.Animating = false;
                return;
            }
            viewer.ScrollToVerticalOffset(offset + step);
        };
        CompositionTarget.Rendering += state.Tick;
    }

    private static bool IsOverChart(DependencyObject? d)
    {
        for (; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is WpfPlot) return true;
        return false;
    }
}
