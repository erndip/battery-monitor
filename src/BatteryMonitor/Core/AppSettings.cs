using System.Text.Json;
using Microsoft.Win32;

namespace BatteryMonitor.Core;

public sealed class AppSettings
{
    public const int MinPollSeconds = 1, MaxPollSeconds = 600;
    public const int MinRetentionHours = 1, MaxRetentionHours = 31 * 24;

    public static readonly int[] PollPresets = [1, 2, 5, 10, 30, 60, 120, 300, 600];
    public static readonly int[] RetentionPresets = [1, 6, 24, 3 * 24, 7 * 24, 14 * 24, 31 * 24];
    public static readonly string[] Themes = ["System", "Light", "Dark"];
    public static readonly string[] ScrollSpeeds = ["Slow", "Normal", "Fast"];

    public int PollSeconds { get; set; } = 60;
    public int RetentionHours { get; set; } = 24;
    public bool StartMinimized { get; set; } = true;
    public string Theme { get; set; } = "System";
    public string ScrollSpeed { get; set; } = "Normal";
    public int ChartRangeMinutes { get; set; } = 24 * 60;
    public List<string> ExpandedSections { get; set; } = ["charge", "power"];

    public TimeSpan PollInterval => TimeSpan.FromSeconds(PollSeconds);
    public TimeSpan Retention => TimeSpan.FromHours(RetentionHours);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Load(string path)
    {
        AppSettings settings;
        try
        {
            settings = File.Exists(path)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings()
                : new AppSettings();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Settings unreadable, using defaults");
            settings = new AppSettings();
        }
        settings.Clamp();
        return settings;
    }

    public void Save(string path)
    {
        Clamp();
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }

    /// <summary>Brings every value back into range. settings.json is user-editable, so a
    /// hand-edited or corrupted file (nulls, unknown names) must not crash the app.</summary>
    public void Clamp()
    {
        PollSeconds = Math.Clamp(PollSeconds, MinPollSeconds, MaxPollSeconds);
        RetentionHours = Math.Clamp(RetentionHours, MinRetentionHours, MaxRetentionHours);
        ChartRangeMinutes = Math.Clamp(ChartRangeMinutes, 15, RetentionHours * 60);
        if (!Themes.Contains(Theme)) Theme = "System";
        if (!ScrollSpeeds.Contains(ScrollSpeed)) ScrollSpeed = "Normal";
        ExpandedSections = ExpandedSections?.Where(s => s is not null).Distinct().ToList() ?? [];
    }

    public static string FormatDuration(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{t.TotalDays:0.#} day{(t.TotalDays == 1 ? "" : "s")}"
        : t.TotalHours >= 1 ? $"{t.TotalHours:0.#} hour{(t.TotalHours == 1 ? "" : "s")}"
        : t.TotalMinutes >= 1 ? $"{t.TotalMinutes:0.#} min"
        : $"{t.TotalSeconds:0} sec";
}

/// <summary>
/// Launch-at-login via HKCU\...\Run, the same value the installer writes, so the
/// app toggle and installer checkbox stay in sync. Also honours the Task Manager /
/// Settings "Startup apps" switch, which lives under StartupApproved.
/// </summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    public const string ValueName = "BatteryMonitor";
    public const string StartupArg = "--startup";

    public static bool IsEnabled
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            if (run?.GetValue(ValueName) is not string) return false;
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            // First byte 0x02/0x06 = enabled, 0x03 = disabled by the user in Task Manager.
            return approved?.GetValue(ValueName) is not byte[] { Length: > 0 } flags || (flags[0] & 1) == 0;
        }
    }

    public static void SetEnabled(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
        approved?.DeleteValue(ValueName, throwOnMissingValue: false);
        if (enabled)
            run.SetValue(ValueName, $"\"{Environment.ProcessPath}\" {StartupArg}");
        else
            run.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
