using BatteryMonitor.Core;
using ScottPlot;

namespace BatteryMonitor.UI;

public static class Formatting
{
    public static string StateText(Sample s)
    {
        var f = s.Flags;
        if (f.HasFlag(PowerFlags.Charging)) return "Charging";
        if (f.HasFlag(PowerFlags.AcOnline)) return s.ChargePercent >= 95 ? "Fully charged" : "Plugged in, not charging";
        if (f.HasFlag(PowerFlags.Critical)) return "Critical";
        return "On battery";
    }

    public static string Duration(int? seconds)
    {
        if (seconds is not { } s || s <= 0) return "—";
        var t = TimeSpan.FromSeconds(s);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : $"{t.Minutes} min";
    }

    /// <summary>Power source as a step level for the timeline chart: 0 battery, 1 plugged in, 2 charging.</summary>
    public static double StateLevel(Sample s) =>
        s.Flags.HasFlag(PowerFlags.Charging) ? 2 : s.Flags.HasFlag(PowerFlags.AcOnline) ? 1 : 0;
}

/// <summary>Describes one expandable statistic: how to pull its value from a sample and how to draw it.</summary>
public sealed record StatDefinition(
    string Key,
    string Title,
    string Description,
    string Unit,
    string Format,
    Func<Sample, BatteryInfo?, double?> Value,
    Color Color,
    double? YMin = null,
    double? YMax = null,
    bool Step = false,
    string[]? LevelLabels = null)
{
    public string FormatValue(double? v) =>
        v is not { } d || double.IsNaN(d) ? "—"
        : LevelLabels is not null ? LevelLabels[(int)Math.Clamp(Math.Round(d), 0, LevelLabels.Length - 1)]
        : $"{d.ToString(Format)} {Unit}".TrimEnd();

    public static readonly StatDefinition[] All =
    [
        new("charge", "Charge", "Remaining charge as a share of full capacity", "%", "0.0",
            (s, _) => s.ChargePercent, Color.FromHex("#10B981"), YMin: 0, YMax: 100),
        new("power", "Power", "Positive while charging, negative on battery", "W", "0.00",
            (s, _) => s.RateMw / 1000.0, Color.FromHex("#3B82F6")),
        new("state", "Power source", "On battery, plugged in, or charging", "", "0",
            (s, _) => Formatting.StateLevel(s), Color.FromHex("#F59E0B"), YMin: -0.2, YMax: 2.2, Step: true,
            LevelLabels: ["On battery", "Plugged in", "Charging"]),
        new("runtime", "Time remaining", "Estimated time to empty, or to full while charging", "h", "0.00",
            (s, _) => s.TimeRemainingSec / 3600.0, Color.FromHex("#8B5CF6"), YMin: 0),
        new("capacity", "Remaining capacity", "Energy left in the battery", "Wh", "0.00",
            (s, _) => s.RemainingMwh / 1000.0, Color.FromHex("#14B8A6"), YMin: 0),
        new("voltage", "Voltage", "Battery terminal voltage", "V", "0.000",
            (s, _) => s.VoltageMv / 1000.0, Color.FromHex("#EC4899")),
        new("health", "Battery health", "Full-charge capacity as a share of design capacity", "%", "0.0",
            (s, info) => info is { DesignMwh: > 0 } ? s.FullMwh * 100.0 / info.DesignMwh : null,
            Color.FromHex("#EF4444")),
        new("temperature", "Temperature", "Battery temperature (not reported by every laptop)", "°C", "0.0",
            (s, _) => s.TempDeciC / 10.0, Color.FromHex("#F97316")),
    ];
}
