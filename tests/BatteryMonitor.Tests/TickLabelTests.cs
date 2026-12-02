using System.Globalization;
using BatteryMonitor.UI;

namespace BatteryMonitor.Tests;

public class TickLabelTests
{
    public TickLabelTests()
    {
        // Labels follow the user's culture; pin it so the expectations are stable.
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
    }

    [Fact]
    public void Date_appears_on_first_tick_and_when_the_day_changes()
    {
        var ticks = new[] { 20, 22, 24, 26 }.Select(h => new DateTime(2026, 12, 1).AddHours(h)).ToArray();

        var labels = CompactDateTicks.Labels(ticks, currentYear: 2026);

        Assert.Equal(["8:00 PM\nDec 1", "10:00 PM", "12:00 AM\nDec 2", "2:00 AM"], labels);
    }

    [Fact]
    public void Whole_day_ticks_show_only_dates()
    {
        var ticks = new[] { 0, 3, 6 }.Select(d => new DateTime(2026, 11, 28).AddDays(d)).ToArray();

        Assert.Equal(["Nov 28", "Dec 1", "Dec 4"], CompactDateTicks.Labels(ticks, currentYear: 2026));
    }

    [Fact]
    public void Seconds_and_other_years_are_shown_when_needed()
    {
        var t = new DateTime(2025, 12, 31, 23, 59, 30);

        var labels = CompactDateTicks.Labels([t, t.AddSeconds(15), t.AddSeconds(30)], currentYear: 2026);

        Assert.Equal(["11:59:30 PM\nDec 31, 2025", "11:59:45 PM", "12:00:00 AM\nJan 1"], labels);
    }
}
