namespace SmoothBudget.Core.Commute;

/// <summary>One train between two stations on one service day, in the agency's local time.</summary>
/// <param name="ScheduledDeparts">As published; <paramref name="Departs"/> differs once the live feed moves it.</param>
/// <param name="Live">The live feed has this train.</param>
public sealed record TrainTime(
    TransitTrip Trip, DateOnly ServiceDate, TransitCall From, TransitCall To, DateTime Departs, DateTime Arrives, DateTime ScheduledDeparts, bool Live = false)
{
    public int LateMinutes => (int)Math.Round((Departs - ScheduledDeparts).TotalMinutes);
}

/// <summary>Getting to report: leave home by this time to catch this train, with the one before it as a backup.</summary>
/// <param name="ArriveBy">The latest the train can reach the airport: report less your buffer and the walk from the station.</param>
public sealed record CommuteOut(DateTime LeaveBy, TrainTime Train, TrainTime? Backup, DateTime ArriveBy);

/// <summary>Getting home after release: the first train after you'd reach the airport station, and when you'd be home.</summary>
public sealed record CommuteHome(TrainTime Train, DateTime Home);

/// <summary>
/// The commute planner (plan 5.4, L10, DECISIONS.md 416). Pure: the timetable, your station and minutes in; the trains out.
/// Times are local to the agency (the same zone as a Denver base).
/// </summary>
public static class CommutePlanner
{
    /// <summary>The longest a train ride (or a wait) is looked for before the time asked about.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(6);

    /// <summary>Every train from one station to another on the service days that can touch the given days.</summary>
    public static IEnumerable<TrainTime> Trains(Timetable t, string from, string to, DateOnly firstDay, DateOnly lastDay)
    {
        var services = t.Services.ToDictionary(s => s.Id);
        for (var d = firstDay.AddDays(-1); d <= lastDay; d = d.AddDays(1))
        {
            var midnight = d.ToDateTime(TimeOnly.MinValue);
            foreach (var trip in t.Trips)
            {
                if (!services.TryGetValue(trip.Service, out var s) || !s.Runs(d)) continue;
                var a = trip.Calls.FirstOrDefault(c => c.Station == from);
                if (a is null) continue;
                var b = trip.Calls.FirstOrDefault(c => c.Station == to && c.Seq > a.Seq);
                if (b is null) continue;
                var dep = midnight.AddSeconds(a.Departs);
                yield return new TrainTime(trip, d, a, b, dep, midnight.AddSeconds(b.Arrives), dep);
            }
        }
    }

    /// <summary>
    /// The latest train from your station that reaches the airport by report less your buffer and walk, and the one before
    /// it. With <paramref name="live"/>, each train is moved by the live feed first (null drops a cancelled one).
    /// </summary>
    public static CommuteOut? Out(
        Timetable t, string station, DateTime report, int minutesToStation, int minutesFromAirport, int bufferMinutes,
        Func<TrainTime, TrainTime?>? live = null)
    {
        var arriveBy = report.AddMinutes(-(bufferMinutes + minutesFromAirport));
        var day = DateOnly.FromDateTime(arriveBy);
        var options = Trains(t, station, t.Airport, day, day)
            .Select(x => live is null ? x : live(x)).OfType<TrainTime>()
            .Where(x => x.Arrives <= arriveBy && x.Departs >= arriveBy - Window)
            .OrderByDescending(x => x.Departs).ThenBy(x => x.Arrives).ToList();
        if (options.Count == 0) return null;
        var best = options[0];
        var backup = options.FirstOrDefault(x => x.Departs < best.Departs);
        return new CommuteOut(best.Departs.AddMinutes(-minutesToStation), best, backup, arriveBy);
    }

    /// <summary>After release: the first train from the airport once you've walked to its station.</summary>
    public static CommuteHome? Home(Timetable t, string station, DateTime release, int minutesFromAirport, int minutesToStation, Func<TrainTime, TrainTime?>? live = null)
    {
        var atStation = release.AddMinutes(minutesFromAirport);
        var day = DateOnly.FromDateTime(atStation);
        var first = Trains(t, t.Airport, station, day, day.AddDays(1))
            .Select(x => live is null ? x : live(x)).OfType<TrainTime>()
            .Where(x => x.Departs >= atStation && x.Departs <= atStation + Window)
            .OrderBy(x => x.Departs).ThenBy(x => x.Arrives).FirstOrDefault();
        return first is null ? null : new CommuteHome(first, first.Arrives.AddMinutes(minutesToStation));
    }

    /// <summary>
    /// Moves a train by the live feed: its own stop's time or delay, else the nearest earlier stop's delay (delays carry
    /// down the line), else the trip's delay. Null when the trip is cancelled or skips either station.
    /// </summary>
    public static TrainTime? Apply(TrainTime x, IReadOnlyDictionary<string, LiveTrip> feed, TimeZoneInfo zone)
    {
        if (!feed.TryGetValue(x.Trip.Id, out var u)) return x;
        if (u.StartDate is { Length: 8 } sd && sd != x.ServiceDate.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture)) return x;
        if (u.Cancelled || Skipped(x.From) || Skipped(x.To)) return null;
        var midnight = x.ServiceDate.ToDateTime(TimeOnly.MinValue);
        return x with
        {
            Departs = Shift(x.From, departure: true) ?? x.Departs,
            Arrives = Shift(x.To, departure: false) ?? x.Arrives,
            Live = true,
        };

        bool Skipped(TransitCall c) => Find(c) is { Skipped: true };
        LiveStop? Find(TransitCall c) => u.Stops.FirstOrDefault(s => s.Seq == c.Seq || (s.Seq is null && s.Stop == c.Stop));
        int SeqOf(LiveStop s) => s.Seq ?? x.Trip.Calls.FirstOrDefault(c => c.Stop == s.Stop)?.Seq ?? int.MaxValue;
        DateTime? Shift(TransitCall c, bool departure)
        {
            var scheduled = midnight.AddSeconds(departure ? c.Departs : c.Arrives);
            if (Find(c) is { } own)
            {
                var time = departure ? own.DepartureTime ?? own.ArrivalTime : own.ArrivalTime ?? own.DepartureTime;
                // A time far from this run's schedule is another day's run of the same trip (the feed didn't say which).
                if (time is { } epoch && TimeZoneInfo.ConvertTimeFromUtc(DateTimeOffset.FromUnixTimeSeconds(epoch).UtcDateTime, zone) is var local
                    && Math.Abs((local - scheduled).TotalHours) <= 3) return local;
                var delay = departure ? own.DepartureDelay ?? own.ArrivalDelay : own.ArrivalDelay ?? own.DepartureDelay;
                if (delay is { } d) return scheduled.AddSeconds(d);
            }
            var before = u.Stops.Where(s => SeqOf(s) < c.Seq && (s.DepartureDelay ?? s.ArrivalDelay) is not null).MaxBy(SeqOf);
            if (before is not null) return scheduled.AddSeconds((before.DepartureDelay ?? before.ArrivalDelay)!.Value);
            return u.Delay is { } td ? scheduled.AddSeconds(td) : null;
        }
    }
}
