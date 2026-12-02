using System.Management;

namespace BatteryMonitor.Core;

public interface IBatteryReader : IDisposable
{
    string SourceName { get; }

    /// <summary>Returns null when no battery is present or the read failed transiently.</summary>
    BatteryReading? Read();
}

/// <summary>
/// Uses the IOCTL reader, falling back to WMI for good if IOCTL can't find a battery
/// on the first attempts (some virtual/odd drivers only expose WMI).
/// </summary>
public sealed class BatteryReader : IBatteryReader
{
    private IBatteryReader _inner = new IoctlBatteryReader();
    private int _ioctlFailures;
    private bool _everSucceeded;

    public string SourceName => _inner.SourceName;

    public BatteryReading? Read()
    {
        BatteryReading? reading = null;
        try
        {
            reading = _inner.Read();
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"{_inner.SourceName} read failed");
        }

        if (reading is not null)
        {
            _everSucceeded = true;
            return reading;
        }

        if (!_everSucceeded && _inner is IoctlBatteryReader && ++_ioctlFailures >= 3)
        {
            Log.Info("IOCTL reader found no battery; switching to WMI");
            _inner.Dispose();
            _inner = new WmiBatteryReader();
        }
        return null;
    }

    public void Dispose() => _inner.Dispose();
}

public sealed class WmiBatteryReader : IBatteryReader
{
    public string SourceName => "WMI";

    public BatteryReading? Read()
    {
        var status = Query("root\\wmi", "SELECT * FROM BatteryStatus").FirstOrDefault();
        if (status is null) return null;

        int full = Query("root\\wmi", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity")
            .Sum(o => ToInt(o["FullChargedCapacity"]) ?? 0);
        int? cycles = Query("root\\wmi", "SELECT CycleCount FROM BatteryCycleCount")
            .Select(o => ToInt(o["CycleCount"])).FirstOrDefault();
        int? runtime = Query("root\\wmi", "SELECT EstimatedRuntime FROM BatteryRuntime")
            .Select(o => ToInt(o["EstimatedRuntime"])).FirstOrDefault();
        int? tempK10 = Query("root\\wmi", "SELECT Temperature FROM BatteryTemperature")
            .Select(o => ToInt(o["Temperature"])).FirstOrDefault();

        int design = 0;
        string? chemistry = null, manufacturer = null, device = null;
        var staticData = Query("root\\wmi", "SELECT * FROM BatteryStaticData").FirstOrDefault();
        if (staticData is not null)
        {
            design = ToInt(staticData["DesignedCapacity"]) ?? 0;
            manufacturer = staticData["ManufactureName"] as string;
            device = staticData["DeviceName"] as string;
        }

        var flags = PowerFlags.None;
        if (status["PowerOnline"] is true) flags |= PowerFlags.AcOnline;
        if (status["Discharging"] is true) flags |= PowerFlags.Discharging;
        if (status["Charging"] is true) flags |= PowerFlags.Charging;
        if (status["Critical"] is true) flags |= PowerFlags.Critical;

        int? rate = (flags & PowerFlags.Charging) != 0 ? ToInt(status["ChargeRate"])
            : (flags & PowerFlags.Discharging) != 0 ? -ToInt(status["DischargeRate"])
            : 0;
        if (runtime is <= 0 or 0x7FFFFFFF || (flags & PowerFlags.AcOnline) != 0) runtime = null;

        var sample = new Sample(
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ToInt(status["RemainingCapacity"]) ?? 0,
            full,
            rate,
            ToInt(status["Voltage"]),
            flags,
            runtime,
            tempK10 is > 0 ? (int)Math.Round(tempK10.Value - 2731.5) : null);
        return new BatteryReading(sample, new BatteryInfo(design, full, cycles, chemistry, manufacturer, device));
    }

    private static List<ManagementBaseObject> Query(string scope, string query)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, query);
            return searcher.Get().Cast<ManagementBaseObject>().ToList();
        }
        catch (ManagementException)
        {
            // Classes like BatteryStaticData fail with "Generic failure" on many laptops.
            return [];
        }
    }

    /// <summary>
    /// WMI battery properties are mostly uint32, where 0xFFFFFFFF means "unknown".
    /// Unknown or out-of-range values become null; this never throws, so one odd field
    /// can't discard the whole reading.
    /// </summary>
    internal static int? ToInt(object? value) => value switch
    {
        null => null,
        int i => i,
        uint u => u <= int.MaxValue ? (int)u : null,
        long l => l is >= int.MinValue and <= int.MaxValue ? (int)l : null,
        ulong ul => ul <= int.MaxValue ? (int)ul : null,
        IConvertible c => long.TryParse(c.ToString(System.Globalization.CultureInfo.InvariantCulture),
            System.Globalization.CultureInfo.InvariantCulture, out long parsed)
            && parsed is >= int.MinValue and <= int.MaxValue ? (int)parsed : null,
        _ => null,
    };

    public void Dispose() { }
}
