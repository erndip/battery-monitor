using BatteryMonitor.Core;

namespace BatteryMonitor.Tests;

public sealed class StoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bm-tests-" + Guid.NewGuid().ToString("N"));
    private readonly SampleStore _store;

    public StoreTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new SampleStore(Path.Combine(_dir, "history.db"));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static Sample At(long ts, int remaining = 30_000, int? rate = -10_000) =>
        new(ts, remaining, 40_000, rate, 15_000, PowerFlags.Discharging, null, null);

    [Fact]
    public void Insert_then_query_round_trips_all_fields()
    {
        var s = new Sample(1_000, 12_345, 40_000, -9_876, 15_432, PowerFlags.Discharging | PowerFlags.Critical, 3_600, 315);
        var nulls = new Sample(2_000, 12_000, 40_000, null, null, PowerFlags.AcOnline, null, null);
        _store.Insert([s, nulls]);

        var result = _store.Query(0, 10_000, 100);

        Assert.Equal([s, nulls], result);
    }

    [Fact]
    public void Query_returns_raw_rows_when_under_limit_and_buckets_when_over()
    {
        _store.Insert(Enumerable.Range(0, 1000).Select(i => At(i * 1000L, remaining: 30_000 - i)).ToList());

        Assert.Equal(1000, _store.Query(0, 1_000_000, 1000).Count);

        var down = _store.Query(0, 1_000_000, 100);
        Assert.InRange(down.Count, 50, 102);
        Assert.Equal(0, down[0].TimestampMs);
        Assert.Equal(999_000, down[^1].TimestampMs);
        // Extremes survive downsampling.
        Assert.Equal(30_000, down.Max(s => s.RemainingMwh));
        Assert.Equal(29_001, down.Min(s => s.RemainingMwh));
        Assert.True(down.Zip(down.Skip(1)).All(p => p.First.TimestampMs < p.Second.TimestampMs));
    }

    [Fact]
    public void DeleteOlderThan_removes_exactly_rows_before_cutoff()
    {
        _store.Insert(Enumerable.Range(0, 25_000).Select(i => At(i)).ToList());

        long deleted = _store.DeleteOlderThan(12_345);

        Assert.Equal(12_345, deleted);
        Assert.Equal(25_000 - 12_345, _store.RowCount());
        Assert.Equal(12_345, _store.OldestTimestamp());
    }

    [Fact]
    public void DeleteOlderThan_keeps_latest_battery_info()
    {
        _store.InsertInfo(10, new BatteryInfo(50_000, 45_000, 100, null, null, null));
        _store.InsertInfo(20, new BatteryInfo(50_000, 44_000, 101, null, null, null));

        _store.DeleteOlderThan(1_000);

        Assert.Equal(44_000, _store.LatestInfo()!.FullMwh);
    }

    [Fact]
    public void Retention_service_uses_clock_and_retention()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(10 * 3_600_000L);
        _store.Insert(Enumerable.Range(0, 11).Select(h => At(h * 3_600_000L)).ToList());
        using var retention = new RetentionService(_store, () => TimeSpan.FromHours(3), new FixedClock(now));

        retention.RunNow();

        Assert.Equal(7 * 3_600_000L, _store.OldestTimestamp());
        Assert.Equal(4, _store.RowCount());
    }

    [Fact]
    public void Compact_shrinks_file_after_large_delete()
    {
        Seeder.Seed(_store, TimeSpan.FromDays(2), TimeSpan.FromSeconds(5));
        _store.Compact();
        long before = _store.FileSizeBytes();

        _store.DeleteOlderThan(long.MaxValue);
        _store.Compact();

        Assert.True(_store.FileSizeBytes() < before / 4, $"{_store.FileSizeBytes()} vs {before}");
    }

    [Fact]
    public void Export_writes_header_and_rows()
    {
        _store.Insert([At(1_000), At(2_000)]);
        var path = Path.Combine(_dir, "out.csv");

        _store.ExportCsv(path, 0, 10_000);

        var lines = File.ReadAllLines(path);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("Timestamp,Charge(%)", lines[0]);
        Assert.Contains(",75.0,", lines[1]);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
