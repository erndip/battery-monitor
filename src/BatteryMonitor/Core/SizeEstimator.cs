namespace BatteryMonitor.Core;

/// <summary>Math behind the Settings calculator: projected disk and RAM use for a poll rate and retention.</summary>
public static class SizeEstimator
{
    /// <summary>Measured on seeded databases: 30.4 B at 1 s / 31 days, 31.3 B at 10 s / 7 days.</summary>
    public const double DefaultBytesPerRow = 31;

    /// <summary>Empty database: header, schema and the battery_info table.</summary>
    public const long FixedOverheadBytes = 16 * 1024;

    /// <summary>Rows needed before the live file is trusted over the default; smaller
    /// files are dominated by page-level overhead (1,068 rows measured as 61 B/row).</summary>
    public const long CalibrationMinRows = 20_000;

    // Private bytes measured on the Release build (self-contained, ReadyToRun, software
    // rendering) with a 2-million-row database and three charts expanded.

    /// <summary>Only the tray icon has ever run.</summary>
    public const long TrayBaselineBytes = 43L * 1024 * 1024;

    /// <summary>Extra while the window is open (UI, charts, render surfaces).</summary>
    public const long WindowExtraBytes = 36L * 1024 * 1024;

    /// <summary>Extra that stays after the window closes: WPF/Skia native caches are not returned to Windows.</summary>
    public const long AfterWindowExtraBytes = 27L * 1024 * 1024;

    /// <summary>Approximate managed size of one Sample in a List (struct + slack).</summary>
    public const int SampleRamBytes = 64;

    /// <summary>Chart history is capped at this many points per query, whatever the retention.</summary>
    public const int ChartMaxPoints = 4000;

    public static long SampleCount(TimeSpan retention, TimeSpan poll) =>
        poll <= TimeSpan.Zero ? 0 : (long)(retention.TotalSeconds / poll.TotalSeconds);

    public static double BytesPerRow(long fileBytes, long rows) =>
        rows >= CalibrationMinRows ? Math.Max(1, (fileBytes - FixedOverheadBytes) / (double)rows) : DefaultBytesPerRow;

    public static long DiskBytes(long samples, double bytesPerRow) =>
        FixedOverheadBytes + (long)(samples * bytesPerRow);

    /// <summary>Unflushed samples held in RAM between disk writes.</summary>
    public static long BufferBytes(TimeSpan poll) =>
        Math.Max(1, (long)Math.Ceiling(Collector.FlushInterval.TotalSeconds / poll.TotalSeconds)) * SampleRamBytes;

    public static long TrayRamBytes(TimeSpan poll) => TrayBaselineBytes + BufferBytes(poll);

    /// <summary>Charts load at most <see cref="ChartMaxPoints"/> points per series, plus whatever
    /// arrives live while the window is open, so this barely depends on retention.</summary>
    public static long WindowRamBytes(TimeSpan poll) =>
        TrayRamBytes(poll) + WindowExtraBytes + 2L * ChartMaxPoints * SampleRamBytes;

    public static long TrayAfterWindowRamBytes(TimeSpan poll) => TrayRamBytes(poll) + AfterWindowExtraBytes;

    public static string FormatBytes(double bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (1L << 30):0.##} GB",
        >= 1L << 20 => $"{bytes / (1L << 20):0.#} MB",
        >= 1L << 10 => $"{bytes / (1L << 10):0} KB",
        _ => $"{bytes:0} B",
    };
}

/// <summary>Combines downsampled history from disk with samples still waiting in RAM.</summary>
public static class HistoryMerger
{
    public static List<Sample> Merge(List<Sample> fromStore, IReadOnlyList<Sample> pending, long fromMs, long toMs)
    {
        long lastStored = fromStore.Count > 0 ? fromStore[^1].TimestampMs : long.MinValue;
        foreach (var s in pending)
            if (s.TimestampMs > lastStored && s.TimestampMs >= fromMs && s.TimestampMs <= toMs)
                fromStore.Add(s);
        return fromStore;
    }

    /// <summary>A gap wider than this (sleep, shutdown, pause) is drawn as a break in the line.</summary>
    public static long GapThresholdMs(TimeSpan poll, IReadOnlyList<Sample> series)
    {
        long typical = 0;
        if (series.Count > 2)
        {
            var deltas = new long[series.Count - 1];
            for (int i = 1; i < series.Count; i++) deltas[i - 1] = series[i].TimestampMs - series[i - 1].TimestampMs;
            Array.Sort(deltas);
            typical = deltas[deltas.Length / 2];
        }
        return (long)(Math.Max(poll.TotalMilliseconds, typical) * 2.5);
    }
}
