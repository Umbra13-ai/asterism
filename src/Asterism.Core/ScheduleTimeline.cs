namespace Asterism.Core;

/// <summary>One row of the Next 24 hours timeline and its runs, earliest first.</summary>
public sealed record TimelineRow(string Name, bool Group, List<(ScheduleConfig Schedule, double Time)> Runs);

/// <summary>A stretch of one schedule's runs: a single wake (Count 1) or wakes close enough together to draw as a bar.</summary>
public sealed record TimelineSegment(double Start, double End, int Count);

/// <summary>What the Schedules page timeline shows: which rows, and how each schedule's runs are drawn.</summary>
public static class ScheduleTimeline
{
    /// <summary>Wakes this close together (or closer) are drawn as one bar.</summary>
    public const double JoinSeconds = 30 * 60;

    /// <summary>Today in Eastern time, midnight to the next midnight, as Unix seconds (23 or 25 hours on clock-change days).</summary>
    public static (double Start, double End) Today(double now)
    {
        var day = TimeHelper.FromUnixSecondsEastern(now).Date;
        return (TimeHelper.EasternToUnix(day), TimeHelper.EasternToUnix(day.AddDays(1)));
    }

    /// <summary>
    /// The rows for the wakes from <paramref name="from"/> up to <paramref name="to"/>: one per platform with a wake in
    /// that time (named by <paramref name="platformName"/> from the agent's provider) and one "Groups" row for group wakes.
    /// Only active schedules count, and none before the schedule was made; rows without a wake are left out.
    /// Rows are ordered by their first wake.
    /// </summary>
    public static List<TimelineRow> Rows(HubConfig cfg, IEnumerable<ScheduleConfig> schedules, double from, double to,
        Func<string?, string> platformName)
    {
        // Enough runs to cover the time at the shortest allowed spacing (at least one a minute).
        var maxRuns = (int)((to - from) / 60 / Math.Max(1, cfg.Settings.ScheduleMinMinutes)) + 2;
        return schedules.Where(s => s.State == "active")
            .SelectMany(s => ScheduleClock.NextRuns(s.Timing, from - 1, maxRuns)
                .Where(t => t >= from && t < to && (s.Created <= 0 || t >= s.Created))
                .Select(t => (Schedule: s, Time: t)))
            .GroupBy(r => r.Schedule.TargetIsGroup ? "" : platformName(ScheduleTargets.Agent(cfg, r.Schedule)?.Provider))
            .Select(g => new TimelineRow(g.Key.Length == 0 ? "Groups" : g.Key, g.Key.Length == 0, g.OrderBy(r => r.Time).ToList()))
            .OrderBy(r => r.Runs[0].Time)
            .ToList();
    }

    /// <summary>Splits one schedule's run times into single wakes and bars of wakes <see cref="JoinSeconds"/> or less apart.</summary>
    public static List<TimelineSegment> Segments(IReadOnlyList<double> times)
    {
        var sorted = times.OrderBy(t => t).ToList();
        var list = new List<TimelineSegment>();
        int j = 0;
        while (j < sorted.Count)
        {
            int k = j;
            while (k + 1 < sorted.Count && sorted[k + 1] - sorted[k] <= JoinSeconds) k++;
            list.Add(new TimelineSegment(sorted[j], sorted[k], k - j + 1));
            j = k + 1;
        }
        return list;
    }
}
