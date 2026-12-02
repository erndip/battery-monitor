namespace BatteryMonitor.Core;

/// <summary>
/// Fills a store with realistic-looking synthetic history (discharge/charge cycles,
/// a nightly sleep gap). Used for testing the size calculator, retention and chart
/// performance: <c>BatteryMonitor.exe --data-dir X --seed DAYS:INTERVAL_SECONDS</c>.
/// </summary>
public static class Seeder
{
    public static long Seed(SampleStore store, TimeSpan span, TimeSpan interval, DateTimeOffset? end = null)
    {
        var rng = new Random(42);
        const int full = 47_000;
        long endMs = (end ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
        long stepMs = (long)interval.TotalMilliseconds;
        long t = endMs - (long)span.TotalMilliseconds;
        double remaining = full * 0.9;
        bool charging = false;
        long written = 0;
        var batch = new List<Sample>(10_000);

        for (; t <= endMs; t += stepMs)
        {
            // Skip 01:00-07:00 UTC each day to simulate the laptop sleeping.
            int hour = DateTimeOffset.FromUnixTimeMilliseconds(t).Hour;
            if (hour is >= 1 and < 7) continue;

            double powerW = charging ? 35 + rng.NextDouble() * 10 : -(8 + rng.NextDouble() * 20);
            remaining = Math.Clamp(remaining + powerW * 1000 * interval.TotalHours, 0, full);
            if (remaining <= full * 0.15) charging = true;
            if (remaining >= full * 0.98) charging = false;

            var flags = charging ? PowerFlags.AcOnline | PowerFlags.Charging : PowerFlags.Discharging;
            int voltage = (int)(14_800 + remaining / full * 2_400 + rng.Next(-30, 30));
            int? runtime = charging ? null : (int)(remaining / -powerW * 3.6);
            batch.Add(new Sample(t, (int)remaining, full, (int)(powerW * 1000), voltage, flags, runtime, null));

            if (batch.Count == batch.Capacity)
            {
                store.Insert(batch);
                written += batch.Count;
                batch.Clear();
            }
        }
        store.Insert(batch);
        written += batch.Count;
        store.InsertInfo(endMs, new BatteryInfo(58_000, full, 701, "LION", "Synthetic", "Seeded battery"));
        return written;
    }
}
