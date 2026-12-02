using BatteryMonitor.Core;

namespace BatteryMonitor.Tests;

public class EstimatorTests
{
    [Theory]
    [InlineData(24, 60, 1_440)]
    [InlineData(744, 1, 2_678_400)]
    [InlineData(1, 600, 6)]
    public void SampleCount_is_retention_over_poll(int hours, int pollSeconds, long expected)
    {
        Assert.Equal(expected, SizeEstimator.SampleCount(TimeSpan.FromHours(hours), TimeSpan.FromSeconds(pollSeconds)));
    }

    [Fact]
    public void BytesPerRow_uses_default_until_enough_rows()
    {
        Assert.Equal(SizeEstimator.DefaultBytesPerRow, SizeEstimator.BytesPerRow(1_000_000, 10));
        Assert.Equal(SizeEstimator.DefaultBytesPerRow, SizeEstimator.BytesPerRow(100_000, 1_068));
        Assert.Equal(40, SizeEstimator.BytesPerRow(SizeEstimator.FixedOverheadBytes + 1_600_000, 40_000), 3);
    }

    [Fact]
    public void Buffer_holds_one_flush_worth_of_samples()
    {
        Assert.Equal(60 * SizeEstimator.SampleRamBytes, SizeEstimator.BufferBytes(TimeSpan.FromSeconds(1)));
        Assert.Equal(SizeEstimator.SampleRamBytes, SizeEstimator.BufferBytes(TimeSpan.FromMinutes(10)));
    }

    [Fact]
    public void Merge_appends_only_newer_pending_samples_in_range()
    {
        var stored = new List<Sample> { S(1_000), S(2_000) };
        var pending = new[] { S(2_000), S(3_000), S(9_000) };

        var merged = HistoryMerger.Merge(stored, pending, 0, 5_000);

        Assert.Equal([1_000, 2_000, 3_000], merged.Select(s => s.TimestampMs));
    }

    [Fact]
    public void Gap_threshold_follows_typical_spacing()
    {
        var series = Enumerable.Range(0, 20).Select(i => S(i * 60_000L)).ToList();
        Assert.Equal(150_000, HistoryMerger.GapThresholdMs(TimeSpan.FromSeconds(1), series));
        Assert.Equal(1_500_000, HistoryMerger.GapThresholdMs(TimeSpan.FromMinutes(10), series));
    }

    [Theory]
    [InlineData(30_000, 40_000, -10_000, null, 3 * 3600)]  // 30 Wh at 10 W → 3 h to empty
    [InlineData(30_000, 40_000, 20_000, null, 1800)]       // 10 Wh to go at 20 W → 30 min to full
    [InlineData(30_000, 40_000, -10_000, 1234, 1234)]      // driver estimate wins
    [InlineData(30_000, 40_000, 0, null, null)]
    public void TimeRemaining(int remaining, int full, int rate, int? runtime, int? expected)
    {
        var s = new Sample(0, remaining, full, rate, null, PowerFlags.None, runtime, null);
        Assert.Equal(expected, s.TimeRemainingSec);
    }

    [Fact]
    public void Settings_clamp_out_of_range_values()
    {
        var s = new AppSettings { PollSeconds = 0, RetentionHours = 10_000, ChartRangeMinutes = 1 };
        s.Clamp();
        Assert.Equal(1, s.PollSeconds);
        Assert.Equal(744, s.RetentionHours);
        Assert.Equal(15, s.ChartRangeMinutes);
    }

    [Fact]
    public void Live_battery_read_is_sane_when_a_battery_exists()
    {
        using var reader = new IoctlBatteryReader();
        var reading = reader.Read();
        if (reading is null) return; // desktop / CI without a battery

        var (s, info) = reading;
        Assert.InRange(s.ChargePercent, 0, 100);
        Assert.True(s.FullMwh > 0);
        Assert.True(info.DesignMwh > 0);
        Assert.InRange(s.VoltageMv ?? 10_000, 3_000, 30_000);
    }

    private static Sample S(long ts) => new(ts, 1, 2, 0, 0, PowerFlags.None, null, null);
}
