using System.Globalization;

namespace Asterism.Core;

public static class TimeHelper
{
    public static readonly string[] AlertTypes = ["report", "brainstorm", "proposal", "reply", "notice"];

    public const string DefaultNodeExe = @"C:\Program Files\nodejs\node.exe";

    private static readonly TimeZoneInfo EasternTz = ResolveEasternTz();

    private static TimeZoneInfo ResolveEasternTz()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.Local; }
    }

    public static string DefaultDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Asterism");

    public static DateTime NowEastern() =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, EasternTz);

    public static DateTime FromUnixSecondsEastern(double unixSeconds) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTimeOffset.FromUnixTimeSeconds((long)unixSeconds).UtcDateTime, EasternTz);

    public static double UnixNow() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    /// <summary>
    /// The Unix time of a clock time in Eastern time. A time skipped when clocks go forward counts as one hour later;
    /// a time that happens twice when clocks go back counts as its first occurrence.
    /// </summary>
    public static double EasternToUnix(DateTime easternClock)
    {
        var dt = DateTime.SpecifyKind(easternClock, DateTimeKind.Unspecified);
        if (EasternTz.IsInvalidTime(dt)) dt = dt.AddHours(1);
        var offset = EasternTz.IsAmbiguousTime(dt) ? EasternTz.GetAmbiguousTimeOffsets(dt).Max() : EasternTz.GetUtcOffset(dt);
        return new DateTimeOffset(dt, offset).ToUnixTimeMilliseconds() / 1000.0;
    }

    public static string FormatShortTime(double? unixSeconds = null)
    {
        var dt = unixSeconds.HasValue ? FromUnixSecondsEastern(unixSeconds.Value) : NowEastern();
        return dt.ToString("h:mm tt", CultureInfo.InvariantCulture);
    }

    public static string FormatDateTime(double? unixSeconds = null)
    {
        var dt = unixSeconds.HasValue ? FromUnixSecondsEastern(unixSeconds.Value) : NowEastern();
        return dt.ToString("yyyy-MM-dd h:mm:ss tt", CultureInfo.InvariantCulture) + " ET";
    }

    public static string FormatDuration(double seconds)
    {
        var s = Math.Max(0, (long)seconds);
        if (s < 60) return $"{s}s";
        if (s < 3600) return $"{s / 60}m";
        var hours = s / 3600;
        var mins = (s % 3600) / 60;
        if (hours < 24) return mins > 0 ? $"{hours}h {mins}m" : $"{hours}h";
        var days = hours / 24;
        var remH = hours % 24;
        return remH > 0 ? $"{days}d {remH}h" : $"{days}d";
    }

    /// <summary>Parses a 24-hour "HH:mm" time. Returns false for anything else.</summary>
    public static bool TryParseClockTime(string? text, out TimeSpan value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        return TimeSpan.TryParseExact(text.Trim(), [@"hh\:mm", @"h\:mm"], CultureInfo.InvariantCulture, out value)
            && value >= TimeSpan.Zero && value < TimeSpan.FromDays(1);
    }

    /// <summary>True when the Eastern time of <paramref name="unixNow"/> falls in [start, end), wrapping past midnight.</summary>
    public static bool InQuietHours(QuietHoursConfig? qh, double unixNow)
    {
        if (qh is null || !qh.Enabled) return false;
        if (!TryParseClockTime(qh.Start, out var start) || !TryParseClockTime(qh.End, out var end)) return false;
        if (start == end) return false;
        var cur = FromUnixSecondsEastern(unixNow).TimeOfDay;
        return start < end ? (cur >= start && cur < end) : (cur >= start || cur < end);
    }
}
