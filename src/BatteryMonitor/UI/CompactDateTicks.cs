using ScottPlot;
using ScottPlot.TickGenerators;

namespace BatteryMonitor.UI;

/// <summary>
/// Time-axis ticks that show the time on every label but the date only on the first
/// tick and wherever the date changes. Tick placement is ScottPlot's own; only the
/// labels are rewritten.
/// </summary>
public sealed class CompactDateTicks : ITickGenerator
{
    private readonly DateTimeAutomatic _inner = new()
    {
        // Size the spacing for the short single-line labels we'll actually mostly show.
        LabelFormatter = t => t.ToString("t"),
    };

    public Tick[] Ticks { get; set; } = [];

    public int MaxTickCount
    {
        get => _inner.MaxTickCount;
        set => _inner.MaxTickCount = value;
    }

    public void Regenerate(CoordinateRange range, Edge edge, PixelLength size, Paint paint, LabelStyle labelStyle)
    {
        _inner.Regenerate(range, edge, size, paint, labelStyle);
        var ticks = _inner.Ticks;
        var majors = ticks.Where(t => t.IsMajor).ToArray();
        var labels = Labels(majors.Select(t => DateTime.FromOADate(t.Position)).ToArray(), DateTime.Now.Year);

        var result = new Tick[ticks.Length];
        for (int i = 0, m = 0; i < ticks.Length; i++)
            result[i] = ticks[i].IsMajor ? new Tick(ticks[i].Position, labels[m++], true) : ticks[i];
        Ticks = result;
    }

    /// <summary>Labels for ticks in ascending order. Ticks that all fall on midnight are
    /// day ticks and show only the date; otherwise the date is a second line that appears
    /// on the first tick and whenever the day changes.</summary>
    public static string[] Labels(IReadOnlyList<DateTime> ticks, int currentYear)
    {
        var labels = new string[ticks.Count];
        if (ticks.Count == 0) return labels;

        string DateText(DateTime t) => t.ToString(t.Year == currentYear ? "MMM d" : "MMM d, yyyy");

        if (ticks.All(t => t.TimeOfDay == TimeSpan.Zero))
        {
            for (int i = 0; i < ticks.Count; i++) labels[i] = DateText(ticks[i]);
            return labels;
        }

        string timeFormat = ticks.Any(t => t.Second != 0 || t.Millisecond != 0) ? "T" : "t";
        DateTime? previousDate = null;
        for (int i = 0; i < ticks.Count; i++)
        {
            var t = ticks[i];
            labels[i] = previousDate == t.Date ? t.ToString(timeFormat) : $"{t.ToString(timeFormat)}\n{DateText(t)}";
            previousDate = t.Date;
        }
        return labels;
    }
}
