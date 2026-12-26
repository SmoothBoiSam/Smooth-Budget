using Microsoft.EntityFrameworkCore;
using SmoothBudget.Api.Data;
using SmoothBudget.Core.Import;
using SmoothBudget.Core.Flights;
using SmoothBudget.Core.Pay;

namespace SmoothBudget.Api.Flights;

/// <summary>
/// The Now section at the top of Flights (L13): what's going on, worked out on the server from your trips and its clock.
/// "off" (no trip today: the next one), "commute" (a trip starts today, before its report: the train and the first
/// flight), "work" (on duty: the screen follows the flight itself, at the airport or in the air), "layover" (released at
/// an overnight, before the next day's report: the van and the hotel) and "done" (the trip's last release, for 12 hours:
/// the train home and the trip's summary).
/// </summary>
/// <param name="ReportUtc">The next report, for "commute" and "layover".</param>
/// <param name="Steps">The trip's progress line, left to right (DECISIONS.md 465).</param>
/// <param name="CommuteLeg">With "commute": "out" (to the trip) or "home" (after its last flight).</param>
public sealed record NowDto(
    string State, TripSummaryDto? Trip, TripDayDto? Day, int? MinutesToReport, string? LeaveBy, CommutePlanDto? Commute, NowNightDto? Night, NowDoneDto? Done,
    DateTime? ReportUtc = null, IReadOnlyList<TripStepDto>? Steps = null, string? CommuteLeg = null);

/// <summary>A step on a trip's progress line (DECISIONS.md 465): "commute", "flight" or "overnight", when it starts and ends, and whether it's done.</summary>
public sealed record TripStepDto(string Kind, string Label, DateTime StartUtc, DateTime EndUtc, bool Done);

/// <summary>The night away you're on (L13): the hotel as you keep it, the next report, and the van.</summary>
/// <param name="VanUtc">The van time you typed for tonight.</param>
/// <param name="SuggestedVanUtc">With none typed: the same gap before report as your last stay at this hotel, else an hour.</param>
public sealed record NowNightDto(
    DateOnly Night, Guid OvernightId, string Airport, string? City, string? Hotel, IReadOnlyList<string> Amenities, int? Rating, string? Notes,
    string? HotelPhone, string? ShuttleBy, string? ShuttleName, string? ShuttlePhone, double? Lat, double? Lon, AirportDto Where, string Report, DateTime ReportUtc, DateTime? VanUtc, DateTime SuggestedVanUtc,
    bool SuggestedFromLastStay);

/// <summary>A trip just finished (L13): what it came to.</summary>
public sealed record NowDoneDto(int Flights, int BlockMinutes, int CreditMinutes, int TafbMinutes, int Nights, long? TotalCents, long? AfterTaxCents, int? FlatNetPercent);

/// <param name="VanUtc">Null clears tonight's van time.</param>
public sealed record VanRequest(DateOnly Night, DateTime? VanUtc);

public sealed partial class FlightsService
{
    /// <summary>How long after the trip home the Now section still shows the trip's summary (DECISIONS.md 465).</summary>
    public const int DoneHours = 18;
    /// <summary>A friend's trip summary stays this long after their last flight is in.</summary>
    public const int FriendDoneHours = 12;
    /// <summary>A flight's card (yours, a friend's, one you track) stays this long after it's in.</summary>
    public const int FlightDoneHours = 6;
    /// <summary>A flight's card shows from this long before it leaves (or once the plane coming in for it is in the air).</summary>
    public const int FlightSoonHours = 3;
    /// <summary>A trip starting within this many hours counts as today's, before report.</summary>
    public const int CommuteHours = 16;
    /// <summary>The van with nothing to go on: this long before report.</summary>
    public const int DefaultVanMinutes = 60;

    /// <summary>
    /// A duty day's report and release in UTC. The schedule prints each in its airport's local time: the report where the
    /// first flight leaves, the release where the last one lands (Central in Kansas City, Mountain in Salt Lake City).
    /// </summary>
    public static (DateTime Report, DateTime Release) WindowUtc(DutyDay d, TimeZoneInfo home)
    {
        var report = At(d.Date, d.Report, d.Legs.FirstOrDefault()?.Origin, home);
        var release = At(d.Release < d.Report ? d.Date.AddDays(1) : d.Date, d.Release, d.Legs.LastOrDefault()?.Destination, home);
        return (report, release < report ? release.AddDays(1) : release);
    }

    /// <summary>A schedule date and time, local at an airport (home when it isn't known), in UTC.</summary>
    public static DateTime At(DateOnly date, TimeOnly time, string? airport, TimeZoneInfo home) =>
        Utc(date.ToDateTime(time), FlightWatchService.Zone(airport is null ? null : Airports.Find(airport)?.Zone, home));

    private async Task<TimeZoneInfo> HomeZoneAsync(Guid householdId, CancellationToken ct) =>
        ScheduleCsvParser.FindZone(await db.Households.Where(h => h.Id == householdId).Select(h => h.TimeZoneId).SingleAsync(ct)) ?? TimeZoneInfo.Utc;

    private static DateTime Utc(DateTime local, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone);

    public async Task<NowDto> NowAsync(Guid householdId, CancellationToken ct)
    {
        var trips = (await TripsAsync(householdId, ct)).Where(t => !t.Dropped && t.Worked.Count > 0).ToList();
        var planes = await PlanesAsync(householdId, ct);
        var now = await NowLocalAsync(householdId, ct);
        var zone = await HomeZoneAsync(householdId, ct);
        var nowUtc = clock.GetUtcNow().UtcDateTime;
        var settings = await db.FlightSettings.AsNoTracking().SingleOrDefaultAsync(s => s.HouseholdId == householdId, ct);
        var carriers = await CarriersAsync(householdId, ct);

        // A trip's card (DECISIONS.md 465) shows from the day before it to 18 hours after the trip home. One on the way wins
        // over one that's done.
        TripWindow? active = null, done = null;
        foreach (var t in trips.Where(t => DayBefore(t, zone) <= nowUtc && nowUtc <= WindowUtc(t.Worked[^1], zone).Release.AddHours(DoneHours + 8)))
        {
            var x = await WindowAsync(householdId, t, zone, settings, ct);
            if (nowUtc >= x.ShowFromUtc && nowUtc <= x.HomeEndUtc) active ??= x;
            else if (nowUtc > x.HomeEndUtc && nowUtc <= x.HomeEndUtc.AddHours(DoneHours)) done = x;
        }
        if (active is not null) return await ActiveAsync(householdId, active, trips, now, nowUtc, zone, planes, carriers, settings, ct);
        if (done is not null)
        {
            var last = done.Trip;
            var trip = await TripAsync(householdId, last.Year, last.Month, last.Pairing.Key, ct);
            var summary = trip is null ? null : new NowDoneDto(
                last.Pairing.Days.Sum(d => d.Legs.Count(l => !l.Deadhead)), last.Pairing.BlockMinutes, last.Pairing.CreditMinutes, last.Pairing.TafbMinutes,
                last.Nights.Count(), trip.Pay?.TotalCents, trip.Pay?.AfterTaxCents, trip.Pay?.FlatNetPercent);
            return new NowDto("done", Summary(last, now, planes), null, null, null, done.Plan?.Home is null ? null : done.Plan, null, summary, null,
                Steps(done, nowUtc, carriers));
        }

        var next = trips.FirstOrDefault(t => t.Pairing.Start > now);
        if (next is null) return new NowDto("off", null, null, null, null, null, null, null);
        var minutes = (int)Math.Ceiling((next.Pairing.Start - now).TotalMinutes);
        // When to leave for it, on a day off too: the train (L10), or your minutes before report.
        var plan = await commute.PlanAsync(householdId, next.Pairing, ct);
        var leaveBy = plan?.Out?.LeaveBy
                      ?? (settings?.LeaveMinutes is { } lm ? next.Pairing.Start.AddMinutes(-lm).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : null);
        return new NowDto("off", Summary(next, now, planes), null, minutes, leaveBy, plan?.Out is null ? null : plan, null, null, Utc(next.Pairing.Start, zone));
    }

    /// <summary>The trip on the way (DECISIONS.md 465): the commute out, a flight, an overnight, or the commute home.</summary>
    private async Task<NowDto> ActiveAsync(Guid householdId, TripWindow x, List<FlownTrip> trips, DateTime now, DateTime nowUtc, TimeZoneInfo zone,
        Dictionary<(DateOnly, string, string), string> planes, Dictionary<string, string> carriers, FlightSettings? settings, CancellationToken ct)
    {
        var t = x.Trip;
        var days = x.Days;
        var overnights = await OvernightsByKeyAsync(householdId, trips, ct);
        var flown = await FlownAsync(householdId, t.FirstDay, t.LastDay, ct);
        var steps = Steps(x, nowUtc, carriers);
        var summary = Summary(t, now, planes);
        int Until(DateTime at) => (int)Math.Ceiling((at - nowUtc).TotalMinutes);
        if (nowUtc < x.CommuteEndUtc)
        {
            var leaveBy = x.Plan?.Out?.LeaveBy
                          ?? (settings?.LeaveMinutes is { } lm ? t.Pairing.Start.AddMinutes(-lm).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : null);
            return new NowDto("commute", summary, Day(t, days[0].Day, overnights, flown, zone), Until(days[0].ReportUtc), leaveBy,
                x.Plan?.Out is null ? null : x.Plan, null, null, days[0].ReportUtc, steps, "out");
        }
        for (var i = 0; i < days.Count; i++)
        {
            var start = i == 0 ? x.CommuteEndUtc : x.NightEndsUtc[i - 1];
            if (nowUtc >= start && nowUtc <= days[i].LastInUtc)
                return new NowDto("work", summary, Day(t, days[i].Day, overnights, flown, zone), nowUtc < days[i].ReportUtc ? Until(days[i].ReportUtc) : null,
                    null, null, null, null, days[i].ReportUtc, steps);
            if (i < days.Count - 1 && nowUtc > days[i].LastInUtc && nowUtc < x.NightEndsUtc[i])
            {
                var night = await NightAsync(householdId, t, days[i].Day, days[i + 1].Day, days[i + 1].ReportUtc, overnights, ct);
                return new NowDto("layover", summary, Day(t, days[i].Day, overnights, flown, zone), Until(days[i + 1].ReportUtc), null, null, night, null,
                    days[i + 1].ReportUtc, steps);
            }
        }
        // After the trip's last flight: the way home.
        return new NowDto("commute", summary, Day(t, days[^1].Day, overnights, flown, zone), null, null, x.Plan?.Home is null ? null : x.Plan, null, null, null,
            steps, "home");
    }

    /// <summary>When a trip's card starts showing: the start of the day before its first day, at home.</summary>
    private static DateTime DayBefore(FlownTrip t, TimeZoneInfo zone) => Utc(t.FirstDay.AddDays(-1).ToDateTime(TimeOnly.MinValue), zone);

    /// <summary>
    /// When each part of a trip happens (DECISIONS.md 465): the card from the day before; the commute out until the train
    /// leaves (else your minutes before report, else report); each day from then, or from the van, to its last flight at the
    /// gate; each overnight to the van, else the next report; the trip home to when you're home (else 90 minutes after release).
    /// </summary>
    private sealed record TripWindow(FlownTrip Trip, List<DayTime> Days, DateTime ShowFromUtc, DateTime CommuteEndUtc, List<DateTime> NightEndsUtc,
        DateTime HomeEndUtc, CommutePlanDto? Plan);

    /// <summary>One flight's times as flown (else as expected, else as scheduled), with its live row when there is one.</summary>
    private sealed record LegTime(DutyDay Day, ScheduleLeg Leg, DateTime StartUtc, DateTime EndUtc, LegWatch? Watch)
    {
        /// <summary>Done once it's touched down (DECISIONS.md 465), not only at the gate.</summary>
        public bool Done(DateTime nowUtc) => nowUtc >= EndUtc || Watch?.ActualOnUtc is not null || Watch?.ActualInUtc is not null;
    }

    private sealed record DayTime(DutyDay Day, DateTime ReportUtc, DateTime ReleaseUtc, List<LegTime> Legs)
    {
        /// <summary>When the day's last flight is at the gate: the overnight (or the way home) starts then.</summary>
        public DateTime LastInUtc => Legs.Count > 0 ? Legs[^1].EndUtc : ReleaseUtc;
    }

    private static List<DayTime> Times(FlownTrip t, TimeZoneInfo zone, IReadOnlyList<LegWatch> watches) =>
        t.Worked.Select(d =>
        {
            var (report, release) = WindowUtc(d, zone);
            var legs = d.Legs.Select(l =>
            {
                var dep = At(d.Date, l.Departure, l.Origin, zone);
                var arr = At(d.Date, l.Arrival, l.Destination, zone);
                if (arr < dep) arr = At(d.Date.AddDays(1), l.Arrival, l.Destination, zone);
                if (dep < report) (dep, arr) = (dep.AddDays(1), arr.AddDays(1));
                var w = watches.FirstOrDefault(x => x.Date == d.Date && x.Flight == l.Flight && x.Origin == l.Origin.ToUpperInvariant());
                return new LegTime(d, l, w?.ActualOutUtc ?? w?.EstimatedOutUtc ?? dep, w?.ActualInUtc ?? w?.EstimatedInUtc ?? arr, w);
            }).ToList();
            return new DayTime(d, report, release, legs);
        }).ToList();

    private Task<List<LegWatch>> WatchesAsync(Guid householdId, FlownTrip t, CancellationToken ct) =>
        db.LegWatches.AsNoTracking().Where(w => w.HouseholdId == householdId && w.Watch == null && !w.Personal && w.Date >= t.FirstDay && w.Date <= t.LastDay).ToListAsync(ct);

    private async Task<Dictionary<string, string>> CarriersAsync(Guid householdId, CancellationToken ct) =>
        await db.CarrierOverrides.AsNoTracking().Where(c => c.HouseholdId == householdId).ToDictionaryAsync(c => c.Flight, c => c.Carrier, ct);

    /// <summary>A day's "HH:mm" at home, in UTC.</summary>
    private static DateTime AtHome(DateOnly date, string hm, TimeZoneInfo zone) =>
        Utc(date.ToDateTime(TimeOnly.ParseExact(hm, "HH:mm", System.Globalization.CultureInfo.InvariantCulture)), zone);

    private async Task<TripWindow> WindowAsync(Guid householdId, FlownTrip t, TimeZoneInfo zone, FlightSettings? settings, CancellationToken ct)
    {
        var days = Times(t, zone, await WatchesAsync(householdId, t, ct));
        var plan = await commute.PlanAsync(householdId, t.Pairing, ct);
        var vans = await db.VanTimes.AsNoTracking().Where(v => v.HouseholdId == householdId && v.Night >= t.FirstDay && v.Night <= t.LastDay)
            .ToDictionaryAsync(v => v.Night, v => DateTime.SpecifyKind(v.VanUtc, DateTimeKind.Utc), ct);
        var report = days[0].ReportUtc;
        var commuteEnd = plan?.Out is { } o ? AtHome(o.Date, o.Train.Departs, zone) : settings?.LeaveMinutes is { } lm ? report.AddMinutes(-lm) : report;
        if (commuteEnd > report) commuteEnd = report;
        var nightEnds = days.Take(days.Count - 1).Select((d, i) =>
            vans.TryGetValue(d.Day.Date, out var van) && van > d.LastInUtc && van < days[i + 1].ReportUtc ? van : days[i + 1].ReportUtc).ToList();
        var last = days[^1];
        var homeEnd = last.ReleaseUtc.AddMinutes(90);
        if (plan?.Home is { } h)
        {
            homeEnd = AtHome(h.Date, h.Home, zone);
            if (homeEnd < AtHome(h.Date, h.Train.Departs, zone)) homeEnd = homeEnd.AddDays(1);
        }
        if (homeEnd < last.LastInUtc) homeEnd = last.LastInUtc.AddMinutes(90);
        return new TripWindow(t, days, DayBefore(t, zone), commuteEnd, nightEnds, homeEnd, plan);
    }

    /// <summary>The trip's progress line (DECISIONS.md 465, 466): the commute, each day's flights, each overnight, the commute home.</summary>
    private static List<TripStepDto> Steps(TripWindow x, DateTime nowUtc, Dictionary<string, string> carriers, bool commutes = true)
    {
        var steps = new List<TripStepDto>();
        if (commutes && x.Plan?.Out is not null) steps.Add(new("commute", "Commute", x.ShowFromUtc, x.CommuteEndUtc, nowUtc >= x.CommuteEndUtc));
        for (var i = 0; i < x.Days.Count; i++)
        {
            var d = x.Days[i];
            // A day's flights are one step (DECISIONS.md 466): a whole trip's flights don't fit across a phone one by one.
            if (d.Legs.Count > 0)
            {
                var route = string.Join(" → ", d.Legs.Select(l => l.Leg.Origin.ToUpperInvariant()).Append(d.Legs[^1].Leg.Destination.ToUpperInvariant()));
                var codes = string.Join(", ", d.Legs.Select(l => FlightCodes.Code(l.Leg.Flight, carriers.GetValueOrDefault(l.Leg.Flight) ?? l.Watch?.SoldAs)));
                steps.Add(new("flight", $"{route} · {codes}", d.Legs[0].StartUtc, d.Legs[^1].EndUtc, d.Legs.All(l => l.Done(nowUtc))));
            }
            if (i < x.Days.Count - 1)
            {
                var end = x.NightEndsUtc.Count > i ? x.NightEndsUtc[i] : x.Days[i + 1].ReportUtc;
                var airport = x.Trip.Nights.FirstOrDefault(n => n.Night == d.Day.Date).Airport ?? d.Legs.LastOrDefault()?.Leg.Destination.ToUpperInvariant() ?? "";
                steps.Add(new("overnight", $"Overnight · {Airports.Find(airport)?.City ?? airport}", d.LastInUtc, end, nowUtc >= end));
            }
        }
        if (commutes && x.Plan?.Home is not null) steps.Add(new("commute", "Commute home", x.Days[^1].LastInUtc, x.HomeEndUtc, nowUtc >= x.HomeEndUtc));
        return steps;
    }

    private async Task<NowNightDto?> NightAsync(Guid householdId, FlownTrip t, DutyDay before, DutyDay after, DateTime reportUtc,
        Dictionary<(string, string), Overnight> overnights, CancellationToken ct)
    {
        if (t.Nights.FirstOrDefault(n => n.Night == before.Date) is not { Airport: not null } n || !overnights.TryGetValue((n.Airport, Cut(n.Hotel, 60)), out var o))
            return null;
        await LookUpAsync(o, ct);
        var van = await db.VanTimes.AsNoTracking().SingleOrDefaultAsync(v => v.HouseholdId == householdId && v.Night == before.Date, ct);
        var lastStay = await db.VanTimes.AsNoTracking().Where(v => v.HouseholdId == householdId && v.OvernightId == o.Id && v.Night < before.Date)
            .OrderByDescending(v => v.Night).FirstOrDefaultAsync(ct);
        var gap = lastStay?.MinutesBeforeReport ?? DefaultVanMinutes;
        return new NowNightDto(before.Date, o.Id, o.Airport, Airports.Find(o.Airport)?.City, o.Hotel.Length > 0 ? o.Hotel : null,
            Has(o), o.Rating, o.Notes, o.HotelPhone, o.ShuttleBy, o.ShuttleName, o.ShuttlePhone, o.Lat, o.Lon, Where(o.Airport),
            after.Report.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), reportUtc, van?.VanUtc, reportUtc.AddMinutes(-gap), lastStay is not null);
    }

    /// <summary>
    /// Tonight's van time (L13), typed after you land: it has to be after the night's release and before the next report.
    /// Null clears it.
    /// </summary>
    public async Task<(bool Found, string? Problem)> SaveVanAsync(Guid householdId, VanRequest req, CancellationToken ct)
    {
        var trips = (await TripsAsync(householdId, ct)).Where(t => !t.Dropped).ToList();
        var trip = trips.FirstOrDefault(t => t.Nights.Any(n => n.Night == req.Night));
        if (trip is null) return (false, null);
        var days = trip.Worked;
        var i = days.ToList().FindIndex(d => d.Date == req.Night);
        if (i < 0 || i + 1 >= days.Count) return (false, null);
        var zone = await HomeZoneAsync(householdId, ct);
        var (releaseUtc, reportUtc) = (WindowUtc(days[i], zone).Release, WindowUtc(days[i + 1], zone).Report);
        var row = await db.VanTimes.SingleOrDefaultAsync(v => v.HouseholdId == householdId && v.Night == req.Night, ct);
        if (req.VanUtc is not { } van)
        {
            if (row is not null) db.VanTimes.Remove(row);
            await db.SaveChangesAsync(ct);
            return (true, null);
        }
        van = DateTime.SpecifyKind(van, DateTimeKind.Utc);
        if (van <= releaseUtc || van >= reportUtc) return (true, "The van has to be after you're released and before your next report.");
        var overnights = await OvernightsByKeyAsync(householdId, trips, ct);
        var n = trip.Nights.First(x => x.Night == req.Night);
        if (!overnights.TryGetValue((n.Airport, Cut(n.Hotel, 60)), out var o)) return (false, null);
        if (row is null)
            db.VanTimes.Add(row = new VanTime { Id = Guid.NewGuid(), HouseholdId = householdId, Night = req.Night, OvernightId = o.Id, CreatedUtc = clock.GetUtcNow().UtcDateTime });
        (row.VanUtc, row.OvernightId, row.MinutesBeforeReport) = (van, o.Id, (int)Math.Round((reportUtc - van).TotalMinutes));
        await db.SaveChangesAsync(ct);
        return (true, null);
    }
}
