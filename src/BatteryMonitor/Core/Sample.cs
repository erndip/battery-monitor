namespace BatteryMonitor.Core;

[Flags]
public enum PowerFlags : byte
{
    None = 0,
    AcOnline = 1,
    Discharging = 2,
    Charging = 4,
    Critical = 8,
}

/// <summary>
/// One poll of the battery. Capacities in mWh, rate in mW (positive = charging,
/// negative = discharging), voltage in mV, temperature in tenths of °C.
/// Nullable fields are ones the hardware may not report.
/// </summary>
public readonly record struct Sample(
    long TimestampMs,
    int RemainingMwh,
    int FullMwh,
    int? RateMw,
    int? VoltageMv,
    PowerFlags Flags,
    int? RuntimeSec,
    int? TempDeciC)
{
    public DateTime LocalTime => DateTimeOffset.FromUnixTimeMilliseconds(TimestampMs).LocalDateTime;

    public double ChargePercent => FullMwh > 0 ? Math.Min(100.0, RemainingMwh * 100.0 / FullMwh) : double.NaN;

    /// <summary>Seconds until empty (discharging) or full (charging), from the
    /// driver estimate when available, otherwise derived from capacity and rate.</summary>
    public int? TimeRemainingSec
    {
        get
        {
            if (RuntimeSec is > 0) return RuntimeSec;
            if (RateMw is not { } rate || rate == 0) return null;
            double mwh = rate > 0 ? FullMwh - RemainingMwh : RemainingMwh;
            return mwh <= 0 ? null : (int)(mwh / Math.Abs(rate) * 3600);
        }
    }
}

/// <summary>Slow-changing battery properties, stored only when they change.</summary>
public sealed record BatteryInfo(
    int DesignMwh,
    int FullMwh,
    int? CycleCount,
    string? Chemistry,
    string? Manufacturer,
    string? DeviceName)
{
    public double HealthPercent => DesignMwh > 0 ? FullMwh * 100.0 / DesignMwh : double.NaN;

    public bool SameMeasurements(BatteryInfo? other) =>
        other is not null && other.DesignMwh == DesignMwh && other.FullMwh == FullMwh && other.CycleCount == CycleCount;
}

public sealed record BatteryReading(Sample Sample, BatteryInfo Info);
