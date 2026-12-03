namespace SmoothBudget.Core.Recurrence;

/// <summary>A trip as home days see it: from report to release, in base local time.</summary>
public sealed record AwayTrip(DateTime Report, DateTime Release);

/// <summary>
/// When a trip's first and last days still count as home (plan 4.1.1, open decision D7): reporting at or after
/// <see cref="ReportFrom"/> leaves the morning at home, and release at or before <see cref="ReleaseBy"/> leaves the evening.
/// </summary>
public sealed record HomeDayCutoffs(TimeOnly ReportFrom, TimeOnly ReleaseBy)
{
    public static readonly HomeDayCutoffs Default = new(new TimeOnly(12, 0), new TimeOnly(18, 0));
}

/// <summary>
/// Works out which days you're home from things the app already knows (plan 4.1.1), so nothing needs entering: a day
/// with no duty is home; a trip's first day is home if you report late enough, and its last day if you're released early
/// enough (a one-day trip needs either); the days in between are away; reserve days are "maybe"; and Days events marked
/// Away are away.
/// </summary>
public static class HomeDays
{
    public static Func<DateOnly, DayStatus> From(
        IEnumerable<AwayTrip> trips, IEnumerable<DateOnly>? reserveDays = null, IEnumerable<(DateOnly From, DateOnly To)>? awayDays = null,
        HomeDayCutoffs? cutoffs = null)
    {
        var c = cutoffs ?? HomeDayCutoffs.Default;
        var status = new Dictionary<DateOnly, DayStatus>();
        void Away(DateOnly d) => status[d] = DayStatus.Away;

        foreach (var t in trips)
        {
            var first = DateOnly.FromDateTime(t.Report);
            var last = DateOnly.FromDateTime(t.Release);
            if (last < first) continue;
            var morningHome = TimeOnly.FromDateTime(t.Report) >= c.ReportFrom;
            var eveningHome = TimeOnly.FromDateTime(t.Release) <= c.ReleaseBy;
            for (var d = first; d <= last; d = d.AddDays(1))
            {
                var home = (d == first && morningHome) || (d == last && eveningHome);
                if (!home) Away(d);
                else status.TryAdd(d, DayStatus.Home); // a day another trip already made away stays away
            }
        }
        foreach (var d in reserveDays ?? []) status.TryAdd(d, DayStatus.Maybe);
        foreach (var (from, to) in awayDays ?? [])
            for (var d = from; d <= to; d = d.AddDays(1)) Away(d);

        return d => status.TryGetValue(d, out var s) ? s : DayStatus.Home;
    }
}
